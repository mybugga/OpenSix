using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    // The background job that makes the GTA VI name lists; null while none runs.
    CancellationTokenSource? gta6NameLists;
    // Asked for again while it ran (the keys or the saved paths arrived), or to start over as a rebuild.
    bool gta6NameListsAgain;
    bool gta6NameListsRebuild;
    // True while a list is really being built (not just checked), which shows the banner unless it was hidden.
    bool gta6NameListsBuilding;
    bool gta6NameListsBannerHidden;

    /// <summary>Tools > Rebuild GTA VI name lists: builds every generated name list again, in the background.</summary>
    public ICommand BuildGta6NameListsCommand { get; }

    bool CanBuildGta6NameLists() => Game is { Kind: GameKind.GtaVi };

    /// <summary>
    /// Makes the name lists OpenSix builds from the user's own GTA VI files, in the background while the browser stays
    /// usable: the script VM's built-in methods from game_scarlett_master.exe, the archive paths (the same build as the
    /// background naming, see <see cref="BuildGta6Names"/>) and the bone names from the skeletons. Started when a GTA VI
    /// install is selected and when its keys or saved paths arrive; only a list that is missing or out of date is built,
    /// unless <paramref name="rebuild"/> asks for all of them again (Tools menu). A banner above the file list says it runs,
    /// the status bar shows how far it got, and the open archives take new paths as they come.
    /// </summary>
    async void StartGta6NameLists(bool rebuild = false)
    {
        if (Game is not { Kind: GameKind.GtaVi } game)
            return;
        if (gta6NameLists is { } running)
        {
            // One job at a time: a rebuild starts over, anything else is checked again when this one ends.
            if (rebuild)
            {
                gta6NameListsRebuild = true;
                running.Cancel();
            }
            else
                gta6NameListsAgain = true;
            return;
        }

        using var job = new CancellationTokenSource();
        gta6NameLists = job;
        gta6NameListsBannerHidden = false;
        var token = job.Token;
        int? paths = null, bones = null, builtIns = null;
        try
        {
            // 1. The built-in script methods (under a second), whenever the executable is there.
            if (File.Exists(game.ExecutablePath))
            {
                var clock = Stopwatch.StartNew();
                if (rebuild || !await Task.Run(() => Gta6ScriptNatives.BuiltInsAreCurrent(game.ExecutablePath), token))
                {
                    StatusMessage = InterfaceLocalization.Text("Ui.Gta6.NameLists.BuiltIns");
                    builtIns = await Task.Run(() => Gta6ScriptNatives.RebuildBuiltIns(game.ExecutablePath, token), token) ?? 0;
                    Infrastructure.PerfLog.Mark($"GTA VI built-in script methods read in {clock.Elapsed.TotalSeconds:F1} s ({builtIns:N0})");
                }
            }

            // The paths and the bones are read from the archives, which need the keys.
            if (KeyStore.Rpf9 is not { } keys || !Directory.Exists(game.Folder))
                return;

            // 2. The archive paths: the saved list, built on when it is partial or from an older format.
            if (KeyStore.PendingRpf9Names is { } pending)
                await pending.WaitAsync(token);
            if (!ReferenceEquals(Game, game))
                return;
            if (KeyStore.Rpf9Names is { } names && (rebuild || names.IsPartial))
            {
                ShowGta6NameListsBanner(true);
                var clock = Stopwatch.StartNew();
                if (await BuildGta6Names(game, keys, names, Rpf9Names.DefaultFile, token))
                    paths = names.Count;
                Infrastructure.PerfLog.Mark($"GTA VI archive paths built in {clock.Elapsed.TotalSeconds:F1} s ({names.Count:N0})");
            }
            token.ThrowIfCancellationRequested();

            // 3. The bone names, from the ped skeletons and, with the paths, the vehicles'.
            if (rebuild || !NameLists.Exists(Gta6BoneNames.DefaultFile))
            {
                ShowGta6NameListsBanner(true);
                StatusMessage = InterfaceLocalization.Text("Ui.Gta6.NameLists.Bones");
                var clock = Stopwatch.StartNew();
                // The clip viewer may have started the same scan already.
                var scanned = !rebuild && gta6BoneNameTask is { IsCompleted: false } started && ReferenceEquals(gta6BoneNameGame, game)
                    ? await started.WaitAsync(token)
                    : await ScanGta6BoneNames(game, keys, token);
                if (ReferenceEquals(Game, game))
                {
                    gta6BoneNames = scanned;
                    bones = scanned.Count;
                }
                Infrastructure.PerfLog.Mark($"GTA VI bone names built in {clock.Elapsed.TotalSeconds:F1} s ({scanned.Count:N0})");
            }

            if (ReferenceEquals(Game, game) && (paths ?? bones ?? builtIns) != null)
                StatusMessage = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NameLists.Done"),
                    KeyStore.Rpf9Names?.Count ?? 0, gta6BoneNames?.Count ?? Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile).Count,
                    Gta6ScriptNatives.Shared.BuiltInCount);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped from the banner (a rebuild starts over below, and a game change says nothing).
            if (ReferenceEquals(Game, game) && !gta6NameListsRebuild && gta6NameLists == null)
                StatusMessage = InterfaceLocalization.Text("Ui.Gta6.NameLists.Cancelled");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            if (ReferenceEquals(Game, game))
                StatusMessage = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NamesFailed"), e.Message);
        }
        finally
        {
            if (ReferenceEquals(gta6NameLists, job))
            {
                gta6NameLists = null;
                ShowGta6NameListsBanner(false);
                bool again = gta6NameListsAgain, startOver = gta6NameListsRebuild;
                gta6NameListsAgain = gta6NameListsRebuild = false;
                if (ReferenceEquals(Game, game) && (startOver || again))
                    StartGta6NameLists(startOver);
            }
        }
    }

    /// <summary>Gathers the bone names again and saves them, as the list the clip viewer uses.</summary>
    Task<Gta6BoneNames> ScanGta6BoneNames(GameInstallation game, Rpf9Keys keys, CancellationToken cancellation)
    {
        // The path list keeps growing on this thread; the scan reads a copy.
        var paths = new Rpf9Names();
        if (KeyStore.Rpf9Names is { } known)
            paths.AddRange(known);
        var scan = Task.Run(() =>
        {
            var scanned = Gta6BoneNames.Scan(game.Folder, keys, paths, cancellation);
            scanned.Save(Gta6BoneNames.DefaultFile);
            return scanned;
        }, cancellation);
        gta6BoneNameGame = game;
        gta6BoneNameTask = scan;
        return scan;
    }

    void ShowGta6NameListsBanner(bool building)
    {
        if (gta6NameListsBuilding == building)
            return;
        gta6NameListsBuilding = building;
        UpdateNotifications();
    }

    /// <summary>
    /// Stops the name lists job, from its banner or when the game changes; the lists still missing are built the next
    /// time. A new job can start at once, while the stopped one winds down.
    /// </summary>
    void CancelGta6NameLists()
    {
        gta6NameListsAgain = gta6NameListsRebuild = false;
        gta6NameLists?.Cancel();
        gta6NameLists = null;
        ShowGta6NameListsBanner(false);
    }

    Notification? Gta6NameListsNotification() => !gta6NameListsBuilding || gta6NameListsBannerHidden || Game?.Kind != GameKind.GtaVi ? null :
        new Notification(InterfaceLocalization.Text("Ui.Gta6.NameLists.Title"), InterfaceLocalization.Text("Ui.Gta6.NameLists.Running"), InfoBlue,
            new NotificationAction(InterfaceLocalization.Text("Ui.Common.Cancel"), CancelGta6NameLists),
            new NotificationAction(InterfaceLocalization.Text("Ui.Gta6.NameLists.Hide"), () =>
            {
                gta6NameListsBannerHidden = true;
                UpdateNotifications();
            }));
}
