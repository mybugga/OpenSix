using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App;

/// <summary>
/// GTA VI's mod loader: OpenSix's plugin beside larp.exe (<see cref="ModsFolder.RunnerPluginFile"/>), which gives the game
/// what is changed and added in the "mods" folder. Whatever needs it, or a newer one, offers to install it and goes on.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Whether there is a mod loader that can give the game changes of a file (<see cref="Gta6ModsArchive.Need"/>); it is offered when not.</summary>
    async Task<bool> ReadyGta6Loader(string name)
    {
        try
        {
            Gta6ModsArchive.Need(Mods!.Root, name);
        }
        catch (Gta6LoaderException need)
        {
            return await OfferGta6Loader(null, need);
        }
        // (Any will do for a Legacy copy.)
        return Mods!.IsPluginInstalled || await OfferGta6Loader(null, new Gta6LoaderException(ModsFolder.NeededLoader, null));
    }

    /// <summary>Installs or updates the mod loader, after asking, for something that can't go on without; false when it isn't to be.</summary>
    internal async Task<bool> OfferGta6Loader(Window? owner, Gta6LoaderException need)
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        if (mods.HasLoader(need.Needed))
            return true;
        var installed = mods.RunnerPluginVersion;
        return AppMessageBox.Show(owner, installed == null ? InterfaceLocalization.Text("Ui.Loader.Missing") : InterfaceLocalization.Text("Ui.Loader.TooOld", need.Needed, installed),
            "OpenSix", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes && await InstallGta6Loader(owner, goingOn: true);
    }

    /// <summary>
    /// Puts the mod loader this OpenSix comes with beside larp.exe (asked for once when larp isn't running) and makes the
    /// "mods" folder. True when it is there afterwards.
    /// </summary>
    /// <param name="goingOn">Something else goes on once it is there, so nothing more is said.</param>
    internal async Task<bool> InstallGta6Loader(Window? owner = null, bool goingOn = false)
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        if (!ModsFolder.IsRunnerFolder(mods.RunnerFolder) && !ChooseGta6RunnerFolder())
            return false;
        bool update = mods.IsPluginInstalled;
        if (update && !mods.IsRunnerPluginOutdated(ModsFolder.ShippedLoader))
        {
            mods.RecordRunner();
            return true;
        }
        if (!File.Exists(ModsFolder.ShippedLoader))
        {
            AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.Loader.FileMissing", ModsFolder.ShippedLoader), "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        for (bool done = false; !done;)
            try
            {
                await Task.Run(() => mods.InstallRunnerPlugin(ModsFolder.ShippedLoader));
                done = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && ModsFolder.FindRunningRunner() != null)
            {
                if (AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.Loader.GameRuns"), "OpenSix", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                    return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.Loader.Failed", e.Message), "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        RefreshGta6RunnerState();
        if (!Gta6Console.IsSet(mods.Root))
            ChooseGta6ConsoleKey();
        if (goingOn)
            return true;
        List<string> said = [update ? InterfaceLocalization.Text("Ui.Loader.Updated", mods.RunnerFolder!)
            : InterfaceLocalization.Text("Ui.Loader.Installed", mods.RunnerFolder!, mods.Root, mods.RunnerAsiFolder)];
        if (Gta6Console.ReadKey(mods.Root) is { } key)
            said.Add(InterfaceLocalization.Text("Ui.Loader.Console", Gta6Console.Display(key)));
        if (mods.RunnerUsesOtherGame())
            said.Add(InterfaceLocalization.Text("Ui.Loader.OtherGame", mods.RunnerGameFolder()!));
        AppMessageBox.Show(owner, string.Join("\n\n", said), "OpenSix", MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    /// <summary>
    /// Asks which key opens the plugin's in-game console (or to leave it out) and saves it in the mods folder. False when
    /// the user cancels: the console stays as it was.
    /// </summary>
    bool ChooseGta6ConsoleKey()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        var window = new Tools.ConsoleKeyWindow(Gta6Console.ReadKey(mods.Root), Gta6Console.IsSet(mods.Root) && Gta6Console.ReadKey(mods.Root) == null,
            mods.RunnerFolder) { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true)
            return false;
        try
        {
            Gta6Console.WriteKey(mods.Root, window.SelectedKey);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show($"The console's key could not be saved.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>Asks where larp.exe is and remembers its folder. False when the user cancels.</summary>
    bool ChooseGta6RunnerFolder()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Where is the program that runs GTA VI? (larp.exe, vodka.exe or tequila.exe)",
            Filter = $"larp, VODKA, Tequila|{ModsFolder.RunnerPattern}",
            InitialDirectory = ModsFolder.IsRunnerFolder(mods.RunnerFolder) ? mods.RunnerFolder : "",
        };
        if (dialog.ShowDialog() != true)
            return false;
        mods.RunnerFolder = ModsFolder.RunnerFolderOf(Path.GetDirectoryName(dialog.FileName));
        settings.Gta6RunnerFolder = mods.RunnerFolder;
        settings.Save();
        RefreshGta6RunnerState();
        return true;
    }

    /// <summary>What the banners say about the mod loader, read once per change (the plugin file and larp's files).</summary>
    sealed record Gta6RunnerState(bool Outdated, string? OtherGame, IReadOnlyList<string> Problems);

    Gta6RunnerState? gta6Runner;

    void RefreshGta6RunnerState()
    {
        gta6Runner = ReadGta6RunnerState(Mods);
        UpdateNotifications();
        CommandManager.InvalidateRequerySuggested();
    }

    async Task RefreshGta6RunnerStateAsync()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return;
        var (state, legacy, update) = await Task.Run(() => (ReadGta6RunnerState(mods), ReadGta6LegacyState(mods), ReadGta6UpdateState(mods)));
        if (!ReferenceEquals(Mods, mods))
            return;
        gta6Runner = state;
        gta6Legacy = legacy;
        gta6Update = update;
        UpdateNotifications();
    }

    static Gta6RunnerState? ReadGta6RunnerState(ModsFolder? mods)
    {
        if (mods is not { LoadedByRunner: true })
            return null;
        // A mods folder an older OpenSix wrote moves to the current layout before anything reads it.
        if (mods.Exists)
            try
            {
                Gta6ModsLayout.PrepareToRead(mods.Root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                System.Diagnostics.Trace.WriteLine($"The GTA VI mods folder could not be brought up to date: {error.Message}");
            }
        return mods.IsPluginInstalled
            ? new Gta6RunnerState(mods.IsRunnerPluginOutdated(ModsFolder.ShippedLoader), mods.RunnerUsesOtherGame() ? mods.RunnerGameFolder() : null,
                mods.RunnerStatus().Problems)
            : null;
    }

    /// <summary>GTA VI's banners: what is wrong with the mod loader, and in Edit mode where changes go when that isn't as usual.</summary>
    void AddGta6Notifications(ModsFolder mods, string? location)
    {
        if (gta6Runner is { Outdated: true })
            Notifications.Add(new Notification(InterfaceLocalization.Text("Ui.Loader.UpdateTitle"), InterfaceLocalization.Text("Ui.Loader.UpdateText"),
                WarnOrange, new NotificationAction(InterfaceLocalization.Text("Ui.Loader.Update"), () => _ = InstallGta6Loader())));
        if (gta6Runner?.OtherGame is { } other)
            Notifications.Add(new Notification("larp loads another game folder",
                $"larp is set to the game in {other}, so what OpenSix puts in this game's \"mods\" folder won't load.",
                WarnOrange, new NotificationAction("ASI Manager", ShowAsiManager)));
        if (gta6Runner is { Problems: [var problem, ..] problems })
            Notifications.Add(new Notification("GTA VI mods had problems the last time the game ran",
                problem + (problems.Count > 1 ? $" (and {problems.Count - 1} more)" : ""),
                WarnOrange, new NotificationAction("ASI Manager", ShowAsiManager)));
        if (Gta6UpdateNotification() is { } update)
            Notifications.Add(update);
        if (Gta6LegacyNotification(mods) is { } legacy)
            Notifications.Add(legacy);
        if (!IsEditMode || location == null || !mods.IsInGame(location + "\\"))
            return;
        if (!mods.IsPluginInstalled)
            Notifications.Add(new Notification(InterfaceLocalization.Text("Ui.Loader.InstallTitle"), InterfaceLocalization.Text("Ui.Loader.InstallText"),
                WarnOrange, new NotificationAction(InterfaceLocalization.Text("Ui.Loader.Install"), () => _ = InstallGta6Loader())));
        else if (IsGta6ArchiveLocation(Current) && mods.HasTwin(location) && !mods.IsInMods(location))
        {
            var target = Current!;
            Notifications.Add(new Notification(InterfaceLocalization.Text("Ui.Legacy.Title"), InterfaceLocalization.Text("Ui.Legacy.Archive"),
                InfoBlue, new NotificationAction(InterfaceLocalization.Text("Ui.Browser.ShowInMods"), () => NavigateToModsFolder(target, null))));
        }
        else if (IsGta6ArchiveLocation(Current) && !mods.IsInMods(location) && settings.Gta6EditTarget == Gta6EditTarget.GameFile && !EditOnlyInMods)
            Notifications.Add(new Notification(InterfaceLocalization.Text("Ui.Edit.GameFileTitle"), InterfaceLocalization.Text("Ui.Edit.GameFileText"),
                InfoBlue, new NotificationAction(InterfaceLocalization.Text("Ui.Edit.ModsSettings"), () => ShowOptions(modsPage: true))));
    }

    static bool IsGta6ArchiveLocation(BrowserNode? node) => node != null && node.Ancestors().Prepend(node).OfType<Rpf9ArchiveNode>().Any();
}
