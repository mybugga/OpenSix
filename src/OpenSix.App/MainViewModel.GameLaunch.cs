using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public ICommand RunGameCommand { get; private set; } = null!;
    public ICommand VerifyGameHelpCommand { get; private set; } = null!;

    void InitializeGameLaunch()
    {
        RunGameCommand = new RelayCommand(() =>
        {
            if (Game is { } game && Application.Current.MainWindow is { } owner)
                LaunchGame(game, owner);
        }, () => Game is { IsConsole: false } && !IsBusy);
        VerifyGameHelpCommand = new RelayCommand(() =>
        {
            if (Application.Current.MainWindow is { } owner)
                StartFromShell(new ProcessStartInfo(GameLaunch.VerifyHelp) { UseShellExecute = true }, owner, "Verify game files");
        });
    }

    internal bool LaunchGame(GameInstallation game, Window owner)
    {
        if (GameLaunch.GetStartInfo(game) is not { } start)
        {
            AppMessageBox.Show(owner, "OpenSix couldn't locate a launcher for this installation.", "Run game",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (settings.CloseArchivesWhenLaunchingGame && Roots.Count > 0)
            CloseArchivesForGameLaunch();
        if (!StartFromShell(start, owner, "Run game"))
            return false;
        if (settings.MinimizeWhenLaunchingGame)
            foreach (Window window in Application.Current.Windows)
                if (window.IsVisible)
                    window.WindowState = WindowState.Minimized;
        return true;
    }

    void CloseArchivesForGameLaunch()
    {
        string? folder = (Current as DiskFolderNode ?? Current?.Ancestors().OfType<DiskFolderNode>().FirstOrDefault())?.FullPath;
        var diskRoots = Roots.OfType<DiskFolderNode>()
            .Select(root => new DiskFolderNode(root.FullPath, null, root.Name, root.ArchiveSession, root.LegacySession, root.ConsoleRoot))
            .ToList();
        ClearBrowserRoots();
        foreach (var root in diskRoots)
            Roots.Add(root);
        var destination = (folder == null ? null : FindNode(folder)) ?? Roots.FirstOrDefault();
        if (destination != null)
            NavigateTo(destination, recordHistory: false);
    }

    static bool StartFromShell(ProcessStartInfo start, Window owner, string action)
    {
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            AppMessageBox.Show(owner, e.Message, action, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }
}
