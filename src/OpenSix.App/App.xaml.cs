using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Xml;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.App;

public partial class App : Application
{
    ResourceDictionary? darkPalette;
    AppAppearance? appliedAppearance;

    /// <summary>The appearance on screen, which a command-line override can set apart from the saved setting.</summary>
    internal static bool IsDark => (Current as App)?.appliedAppearance == AppAppearance.Dark;

    internal void ApplyAppearance(AppAppearance appearance)
    {
        if (appliedAppearance == appearance)
            return;
        bool dark = appearance == AppAppearance.Dark;

        // The light appearance keeps WPF's classic Windows controls, which match OpenIV's Win32 menus, buttons and scroll bars.
        // The dark appearance is a OpenSix addition and uses .NET 10's Fluent dark styles.
#pragma warning disable WPF0001
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.None;
#pragma warning restore WPF0001
        if (dark)
        {
            darkPalette ??= new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/OpenSix.App;component/Themes/DarkPalette.xaml", UriKind.Absolute),
            };
            Resources.MergedDictionaries.Add(darkPalette);
        }
        else if (darkPalette != null)
            Resources.MergedDictionaries.Remove(darkPalette);
        appliedAppearance = appearance;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        PerfLog.Mark("Startup");
        PerfLog.WatchDispatcher(Dispatcher);
        OpenSix.Core.AppDataFolder.MovePreviousSettings();
        Infrastructure.DarkWindowFrame.Register();
        ReportUnhandledErrors();
#if DEBUG
        DebugCrash(e.Args);
#endif
        // The game dialog would otherwise become the main window and end the app when it closes.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        const string coreArgument = "-core:";
        string? requestedCore = e.Args.LastOrDefault(arg => arg.StartsWith(coreArgument, StringComparison.OrdinalIgnoreCase));
        CoreStartupProfile? core = null;
        if (requestedCore != null)
        {
            try
            {
                core = CoreStartupProfile.Open(requestedCore[coreArgument.Length..]);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or XmlException or NotSupportedException)
            {
                AppMessageBox.Show($"OpenSix couldn't load the core file.\n\n{error.Message}", "OpenSix", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
        }
        const string gameArgument = "-core.game:";
        string? gameId = e.Args.LastOrDefault(a => a.StartsWith(gameArgument, StringComparison.OrdinalIgnoreCase))?[gameArgument.Length..];
        const string platformArgument = "-platformID:";
        string? platformId = e.Args.LastOrDefault(a => a.StartsWith(platformArgument, StringComparison.OrdinalIgnoreCase))?[platformArgument.Length..];
        var platform = ConsoleGameFolder.PlatformFromId(platformId);
        GameKind gameKind = GameInstallations.GetGameId(gameId);
        if (platformId != null && platform == null)
        {
            AppMessageBox.Show($"OpenSix couldn't recognize the platform ID \"{platformId}\". Use pc, cell, xenon, or orbis.",
                "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }
        if (platformId == null && gameKind == GameKind.GtaVLegacy && core?.DefaultGame == GameKind.GtaVConsole)
            platform = core.DefaultPlatform;
        if (platform is not (null or Rpf7Platform.Pc) && (gameId == null || gameKind == GameKind.GtaVLegacy))
            gameKind = GameKind.GtaVConsole;
        bool requestedGame = gameId != null || gameKind == GameKind.GtaVConsole;
        var coreInstalls = core?.Installations() ?? [];
        AppSettings settings;
        using (PerfLog.Measure("Load settings"))
            settings = core?.LoadSettings(coreInstalls) ?? AppSettings.Load();
        settings.CoreInstallations = coreInstalls;
        using (PerfLog.Measure("Apply language"))
            InterfaceLocalization.Apply(this, settings.InterfaceLanguage);
        using (PerfLog.Measure("Apply appearance"))
            ApplyAppearance(settings.Appearance);
        // -appearance:dark|light shows this run in that appearance without changing the saved setting.
        const string appearanceArgument = "-appearance:";
        if (e.Args.LastOrDefault(arg => arg.StartsWith(appearanceArgument, StringComparison.OrdinalIgnoreCase)) is { } appearanceText &&
            Enum.TryParse(appearanceText[appearanceArgument.Length..], ignoreCase: true, out AppAppearance requestedAppearance) &&
            Enum.IsDefined(requestedAppearance))
            ApplyAppearance(requestedAppearance);
        // OpenIV's preloader stays up while games are found and the main window loads.
        var splash = new SplashWindow();
        using (PerfLog.Measure("Show splash"))
        {
            splash.Show();
            splash.Paint();
        }
#if DEBUG
        // -debug.splash holds the splash for a few seconds so it can be inspected.
        if (e.Args.Contains("-debug.splash", StringComparer.OrdinalIgnoreCase))
        {
            for (var shown = System.Diagnostics.Stopwatch.StartNew(); shown.Elapsed < TimeSpan.FromSeconds(6);)
            {
                splash.Paint();
                Thread.Sleep(15);
            }
        }
#endif

        // Command line, as in OpenIV: -core.game.select:true|false forces or skips the game dialog.
        bool? forceSelect = null;
        foreach (var arg in e.Args)
        {
            if (arg.Equals("-core.game.select:true", StringComparison.OrdinalIgnoreCase))
                forceSelect = true;
            else if (arg.Equals("-core.game.select:false", StringComparison.OrdinalIgnoreCase))
                forceSelect = false;
        }
        const string installedArgument = "-config.installed:";
        string? installed = e.Args.LastOrDefault(arg => arg.StartsWith(installedArgument, StringComparison.OrdinalIgnoreCase));
        bool showWelcome = installed?.Equals("-config.installed:false", StringComparison.OrdinalIgnoreCase) == true;

        PerfLog.Mark("Splash shown");
        List<GameInstallation> installs;
        using (PerfLog.Measure("Detect games"))
            installs = GameInstallations.Detect(settings);
        if (platform != null)
            installs.RemoveAll(game => game.ArchivePlatform != platform);
        var configured = GameInstallations.Find(installs, settings.DefaultGameFolder, settings.DefaultGameKind, settings.DefaultGamePlatform);
        var last = GameInstallations.Find(installs, settings.LastGameFolder, settings.LastGameKind, settings.LastGamePlatform);
        GameInstallation? game = configured ?? last ?? installs.FirstOrDefault(g => g.Kind == core?.DefaultGame &&
            g.ArchivePlatform == core?.DefaultPlatform)
            ?? (installs.Count == 1 ? installs[0] : null);
        var target = e.Args.FirstOrDefault(a => !a.StartsWith('-') && !a.StartsWith('/'));
        IReadOnlyList<GameKind>? compatibleGames = null;
        Rpf7Platform? targetPlatform = null;
        if (!requestedGame)
        {
            var selection = StartupGameTarget.Select(target, game, installs);
            if (platform == null || selection.Installation == null || selection.Installation.ArchivePlatform == platform)
            {
                game = selection.Installation;
                compatibleGames = selection.CompatibleGames;
                targetPlatform = selection.RequiredPlatform;
            }
        }
        bool showDialog = forceSelect ?? ((settings.ShowGameSelectOnStartup || game == null) && !(target != null && game?.IsConsole == true));
        if (requestedGame)
        {
            if (gameKind == GameKind.Unknown)
            {
                AppMessageBox.Show($"OpenSix doesn't support the game ID \"{gameId}\". Use IV, EFLC, Payne, Five, FiveEnhanced, RDR3, or Six.",
                    "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
            if (platform is not (null or Rpf7Platform.Pc) && gameKind != GameKind.GtaVConsole)
            {
                AppMessageBox.Show($"The platform ID \"{platformId}\" is only available for Grand Theft Auto V.",
                    "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
            var saved = GameInstallations.Find(installs, settings.SavedGameFolder(gameKind, platform), gameKind, platform);
            game = new[] { configured, saved, last }.Concat(installs)
                .FirstOrDefault(g => g?.Kind == gameKind && (platform == null || g.ArchivePlatform == platform));
            showDialog = game == null || forceSelect == true;
        }
        if (showWelcome || showDialog || game == null)
        {
            var dialog = new GameSelectWindow(installs, game, settings, showWelcome, gameKind, platform ?? targetPlatform, compatibleGames);
            splash.Hide();
            if (dialog.ShowDialog() != true || dialog.Selected == null)
            {
                Shutdown();
                return;
            }
            game = dialog.Selected;
            // A folder or archive chosen in the picker opens with that game, as a path on the command line does.
            target = dialog.OpenTarget ?? target;
            splash.Show();
        }

        try
        {
            settings.UseCoreGamePreferences(game);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show($"OpenSix couldn't save the previous game preferences.\n\n{error.Message}", "OpenSix",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }
        splash.ShowGame(game);
        splash.Paint();
        MainWindow window;
        using (PerfLog.Measure("Create main window"))
            window = new MainWindow(new MainViewModel(settings), settings);
        window.ContentRendered += (_, _) => PerfLog.Mark("Main window first frame");
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        // The game opens before the window shows, so its first frame has the game's folders. The slow parts (the saved
        // GTA VI file names, archives opened from the command line or the last session) follow with the window on screen.
        using (PerfLog.Measure("Initialize game"))
            window.ViewModel.Initialize(game);
        using (PerfLog.Measure("Show main window"))
            window.Show();
        PerfLog.Mark("Main window shown");
        splash.Close();
        window.Activate();
        FinishStartup(window, settings, target, e.Args);
    }

    async void FinishStartup(MainWindow window, AppSettings settings, string? target, string[] args)
    {
        // OpenIV-style command line: an archive or folder path, optionally followed by /search:<text>.
        await window.ViewModel.FinishStartupAsync(target);
        PerfLog.Mark("Startup finished");
        var search = args.FirstOrDefault(a => a.StartsWith("/search:", StringComparison.OrdinalIgnoreCase));
        if (search != null)
            window.ViewModel.SearchText = search["/search:".Length..];
        if (settings.CheckForUpdatesOnStartup || (settings.InstallUpdatesAutomatically && ReleaseUpdates.CanInstall))
            _ = window.ViewModel.CheckForUpdatesAsync(userInitiated: false);
        await PerfLog.RunNavigationScript(window.ViewModel.OpenPath);
    }

    /// <summary>
    /// Errors nothing else handled open OpenIV's application error window. The window shows the error and closes OpenSix
    /// when it is closed, as OpenIV's does.
    /// </summary>
    void ReportUnhandledErrors()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ApplicationErrorWindow.Report(args.Exception);
        };
        // A task's error that nothing awaited arrives on the finalizer thread; the window opens on the UI thread.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            if (args.Exception.InnerExceptions.All(error => error is OperationCanceledException) || Dispatcher.HasShutdownStarted)
                return;
            Exception error = args.Exception.InnerExceptions.Count == 1 ? args.Exception.InnerExceptions[0] : args.Exception;
            Dispatcher.BeginInvoke(() => ApplicationErrorWindow.Report(error));
        };
        // An error on another thread ends the process. The UI thread shows it first if it can within a few seconds, as
        // OpenIV's fatal error window; errors on the UI thread itself have already reached DispatcherUnhandledException.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is not Exception error || Dispatcher.CheckAccess() || Dispatcher.HasShutdownStarted)
                return;
            try
            {
                Dispatcher.Invoke(() => ApplicationErrorWindow.ShowFatal(error), DispatcherPriority.Send, CancellationToken.None,
                    TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // The process is ending; nothing more can be reported.
            }
        };
    }

#if DEBUG
    /// <summary>
    /// Debug builds only: <c>-debug.crash:ui</c> throws on the UI thread once the main window is up, <c>-debug.crash:thread</c>
    /// on a background thread, and <c>-debug.crash:task</c> in an unobserved task, to check the application error window.
    /// </summary>
    void DebugCrash(string[] args)
    {
        const string argument = "-debug.crash:";
        string? kind = args.LastOrDefault(arg => arg.StartsWith(argument, StringComparison.OrdinalIgnoreCase))?[argument.Length..];
        if (kind == null)
            return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            switch (kind.ToLowerInvariant())
            {
                case "thread":
                    new Thread(() => throw new InvalidOperationException("Debug crash on a background thread.")) { IsBackground = true }.Start();
                    break;
                case "task":
                    _ = Task.Run(() => throw new InvalidOperationException("Debug crash in an unobserved task."));
                    Task.Delay(500).ContinueWith(_ => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); });
                    break;
                default:
                    throw new InvalidOperationException("Debug crash on the UI thread. The archive index could not be read because " +
                        "the stream ended before the expected 16 bytes of the entry header.");
            }
        };
        timer.Start();
    }
#endif
}
