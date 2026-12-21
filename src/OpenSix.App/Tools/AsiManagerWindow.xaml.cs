using System.IO;
using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

public partial class AsiManagerWindow : Window
{
    readonly ModsFolder mods;
    readonly AsiManager? manager;
    readonly AppSettings? settings;
    readonly Func<Task<bool>>? installRunnerPlugin;
    readonly Func<bool>? chooseRunnerFolder;
    readonly Func<bool>? chooseConsoleKey;

    /// <summary>GTA V: the ASI loader and OpenSix.asi in the game folder.</summary>
    public AsiManagerWindow(ModsFolder mods, AppSettings settings, string gameShortName = "GTA V")
    {
        InitializeComponent();
        Heading.Text = $"{gameShortName} - ASI Manager";
        PluginNote.Text = $"You need to install ASI Loader and OpenSix.asi plugin for your {gameShortName}, otherwise game will not load modified RPF archive.";
        this.mods = mods;
        this.settings = settings;
        manager = new AsiManager(mods);
        Refresh();
    }

    /// <summary>GTA VI: OpenSix's plugin beside larp.exe, which loads the mods folder and the asi folder.</summary>
    public AsiManagerWindow(ModsFolder mods, string gameShortName, Func<Task<bool>> installRunnerPlugin, Func<bool> chooseRunnerFolder,
        Func<bool> chooseConsoleKey)
    {
        InitializeComponent();
        Heading.Text = $"{gameShortName} - ASI Manager";
        PluginNote.Text = $"OpenSix's plugin (xinput1_4.dll beside larp.exe) makes {gameShortName} read the copies in the \"mods\" folder instead of " +
                          $"its own files, and loads the *.asi plugins in the \"asi\" folder.";
        OnlineNote.Visibility = Visibility.Collapsed;
        this.mods = mods;
        this.installRunnerPlugin = installRunnerPlugin;
        this.chooseRunnerFolder = chooseRunnerFolder;
        this.chooseConsoleKey = chooseConsoleKey;
        Refresh();
    }

    /// <summary>One band: a plugin (or setting), its state, and the one thing the button does.</summary>
    sealed class Panel(string title, string description, string stateText, string actionText, string details, bool canAct, Func<Task> act)
    {
        public string Title { get; } = title;
        public string Description { get; } = description;
        public string StateText { get; } = stateText;
        public string ActionText { get; } = actionText;
        public string Details { get; } = details;
        public bool CanAct { get; } = canAct;
        public Func<Task> Act { get; } = act;
    }

    static string StateText(AsiState state) => state switch
    {
        AsiState.Installed => "INSTALLED",
        AsiState.Disabled => "DISABLED",
        AsiState.UpdateRequired => "UPDATE REQUIRED",
        _ => "NOT INSTALLED",
    };

    static string ActionText(AsiState state) => state switch
    {
        AsiState.Installed or AsiState.Disabled => "Uninstall",
        AsiState.UpdateRequired => "Update",
        _ => "Install",
    };

    Panel ComponentPanel(AsiComponent component)
    {
        var state = manager!.DisplayState(component);
        var details = new List<string>();
        if (component.ForeignDescription is { } other)
            details.Add($"Another program's {component.FileName} is there ({other}). Installing keeps it as " +
                        $"{Path.GetFileName(component.BackupPath)}, and Uninstall puts it back.");
        else if (component.IsPresent)
            details.Add($"Installed: {component.InstalledPath}" + (component.InstalledVersion.Length > 0 ? $" (version {component.InstalledVersion})" : ""));
        if (component.HasPayload && component.OfferedVersion.Length > 0)
            details.Add($"Available: version {component.OfferedVersion}");
        bool uninstall = state is AsiState.Installed or AsiState.Disabled;
        return new Panel(component.Title, component.Description, StateText(state), ActionText(state), string.Join("\n", details),
            uninstall || component.HasPayload, () =>
            {
                if (uninstall)
                    component.Uninstall();
                else
                {
                    component.Install();
                    if (component == manager.ModsPlugin && component.IsPresent && !mods.Exists)
                        OfferModsFolder();
                }
                return Task.CompletedTask;
            });
    }

    IEnumerable<Panel> RunnerPanels()
    {
        string payload = Path.Combine(AppContext.BaseDirectory, "plugins", "gta6-larp", ModsFolder.RunnerPluginFile);
        var state = !mods.IsRunnerPluginInstalled ? AsiState.NotInstalled : mods.IsRunnerPluginOutdated(payload) ? AsiState.UpdateRequired : AsiState.Installed;
        var details = new List<string>();
        if (mods.RunnerPluginVersion is { } version)
            details.Add($"Installed: {Path.Combine(mods.RunnerFolder!, ModsFolder.RunnerPluginFile)} (version {version})");
        var (_, problems) = mods.RunnerStatus();
        foreach (string problem in problems)
            details.Add("The last time the game ran: " + problem);
        if (mods.RunnerLogsFolder is { } logs && state != AsiState.NotInstalled)
            details.Add($"Log: {Path.Combine(logs, "opensix-mods.log")}");
        yield return new Panel("Mods support", "Loads the \"mods\" folder and the *.asi plugins of the \"asi\" folder into the game larp runs.",
            StateText(state), ActionText(state), string.Join("\n", details), state != AsiState.NotInstalled || File.Exists(payload), async () =>
            {
                if (state == AsiState.Installed)
                    await Task.Run(mods.UninstallRunnerPlugin);
                else
                    await installRunnerPlugin!();
            });

        string? consoleKey = Gta6Console.ReadKey(mods.Root);
        yield return new Panel("In-game console", "A console over the game for commands: spawn vehicles, peds and objects, give weapons, teleport, check models.",
            consoleKey == null ? "OFF" : $"KEY: {Gta6Console.Display(consoleKey)}", "Change...",
            consoleKey == null ? "" : $"Binds, history and autoexec.cfg: {Path.Combine(mods.Root, OpenSix.Core.Formats.Gta6.Port.Gta6ModsPaths.Console)}",
            true, () =>
            {
                chooseConsoleKey!();
                return Task.CompletedTask;
            });

        string? otherGame = mods.RunnerUsesOtherGame() ? mods.RunnerGameFolder() : null;
        yield return new Panel("larp", mods.RunnerFolder == null
                ? "OpenSix doesn't know where larp.exe is yet."
                : $"In {mods.RunnerFolder}.",
            mods.RunnerFolder == null ? "NOT FOUND" : otherGame != null ? "OTHER GAME" : "OK", "Change...",
            otherGame != null
                ? $"larp is set to the game in {otherGame}, not this one ({mods.GameRoot}), so what OpenSix puts in this \"mods\" folder won't load. " +
                  "Use this game sets game_dir in larp's options.ini."
                : mods.RunnerGameFolder() is { } game ? $"Game folder: {game}" : "",
            true, () =>
            {
                chooseRunnerFolder!();
                return Task.CompletedTask;
            });
        if (otherGame != null)
            yield return new Panel("Use this game", "Points larp at this game folder.", "", "Use this game", "", true, () =>
            {
                if (AppMessageBox.Show(this, $"Set larp's game folder to {mods.GameRoot}?\n\nThis changes game_dir in larp's options.ini.",
                        "ASI Manager", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    mods.SetRunnerGameFolder();
                return Task.CompletedTask;
            });
    }

    void Refresh()
    {
        if (manager == null)
        {
            Panels.ItemsSource = RunnerPanels().ToList();
            PayloadNote.Visibility = Visibility.Collapsed;
            return;
        }
        Panels.ItemsSource = manager.Components.Select(ComponentPanel).ToList();
        OpenIvNote.Visibility = manager.IsOpenIvPluginPresent ? Visibility.Visible : Visibility.Collapsed;
        bool missing = manager.Components.Any(c => !c.HasPayload);
        PayloadNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        PayloadNote.Text = $"Some plugin files are missing from this copy of OpenSix (expected in {AsiManager.PayloadFolder}). " +
                           "Download OpenSix again to install them from here.";
    }

    async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not Panel panel)
            return;
        IsEnabled = false;
        try
        {
            await panel.Act();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppMessageBox.Show(this, $"{panel.ActionText} failed" + (manager == null && ModsFolder.FindRunningRunner() != null
                ? " while the game runs: close it and try again." : ".") + $"\n\n{ex.Message}",
                "ASI Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
        Refresh();
    }

    /// <summary>After installing the mods plugin: offer to create the "mods" folder and pick the editing notification settings.</summary>
    void OfferModsFolder()
    {
        if (CreateModsFolderWindow.Ask(this) is not { } choice)
            return;
        try
        {
            Directory.CreateDirectory(mods.Root);
            settings!.EditingOutOfModsFolderNotification = choice.Notify;
            settings.AllowEditModeOnlyInModsFolder = choice.Notify && choice.OnlyInMods;
            settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, "Unable to create the \"mods\" folder.\n\n" + ex.Message, "ASI Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
