using System.IO;
using System.Text.Json;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App;

/// <summary>
/// After an update of GTA VI, which leaves out of the game what was changed in the version before, or once a Legacy copy was
/// deleted, with what was changed in it (<see cref="Gta6GameUpdate"/>): a banner says what that is, and the user's own changes
/// can be put in again.
/// </summary>
public sealed partial class MainViewModel
{
    const int MostGta6Names = 10;

    /// <summary>What is out of the game: how many of the user's changes, the mods, and whether packages are among those.</summary>
    sealed record Gta6UpdateState(int Own, IReadOnlyList<string> Mods, bool Packages);

    Gta6UpdateState? gta6Update;

    static Gta6UpdateState? ReadGta6UpdateState(ModsFolder? mods)
    {
        if (mods is not { LoadedByRunner: true })
            return null;
        try
        {
            var left = Gta6GameUpdate.ModsOut(mods.GameRoot, mods.Root, KeyStore.Rpf9);
            return new(Gta6GameUpdate.Waiting(mods.Root), left.Names, left.Packages.Count > 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            System.Diagnostics.Trace.WriteLine($"What is out of GTA VI since its files changed could not be read: {error.Message}");
            return null;
        }
    }

    Notification? Gta6UpdateNotification()
    {
        if (gta6Update is not { } update || update.Own + update.Mods.Count == 0)
            return null;
        var (said, actions) = (new List<string>(), new List<NotificationAction>());
        if (update.Own > 0)
        {
            said.Add(InterfaceLocalization.Text("Ui.GameUpdate.Own", update.Own));
            if (KeyStore.Rpf9 != null)
                actions.Add(new NotificationAction(InterfaceLocalization.Text("Ui.GameUpdate.PutBack"), async () =>
                {
                    if (await PutBackGta6Changes(Application.Current.MainWindow))
                        StatusMessage = InterfaceLocalization.Text("Ui.GameUpdate.Done");
                }));
            actions.Add(new NotificationAction(InterfaceLocalization.Text("Ui.GameUpdate.Show"), ShowChangedGta6Files));
        }
        if (update.Mods.Count > 0)
            said.Add(InterfaceLocalization.Text("Ui.GameUpdate.Mods", NamesOf(update.Mods, ", ")));
        if (update.Packages)
            actions.Add(new NotificationAction(InterfaceLocalization.Text("Ui.GameUpdate.Packages"), ShowInstalledPackages));
        return new Notification(InterfaceLocalization.Text("Ui.GameUpdate.Title"), string.Join(" ", said), WarnOrange, [.. actions]);
    }

    static string NamesOf(IReadOnlyCollection<string> names, string between) =>
        string.Join(between, names.Take(MostGta6Names)) + (names.Count > MostGta6Names ? between + "..." : "");

    /// <summary>
    /// Puts what the user changed in again (<see cref="Gta6GameUpdate.PutBack"/>), asking about files that an update may have changed too.
    /// True when all of it is in.
    /// </summary>
    internal async Task<bool> PutBackGta6Changes(Window owner)
    {
        if (Mods is not { LoadedByRunner: true } mods || IsBusy || KeyStore.Rpf9 is not { } keys)
            return false;
        static List<Gta6ModsEdit> Own(IReadOnlyList<Gta6ModsEdit> edits) => [.. edits.Where(edit => Gta6ModsEdits.IsUsers(edit.Owner ?? Gta6ModsEdits.Owner))];
        static string Names(List<Gta6ModsEdit> edits) => NamesOf([.. edits.Select(edit => Path.GetFileName(edit.Name))], "\n");
        List<string> left = [];
        IsBusy = true;
        try
        {
            ReleaseAllArchives();
            async Task<Gta6PutBack> PutBack(IReadOnlyCollection<Gta6ModsEdit>? anyway)
            {
                Gta6PutBack? result = null;
                await Tools.ToolJob.WithLoader(owner, () => Task.Run(() => result = Gta6GameUpdate.PutBack(mods.GameRoot, mods.Root, keys, anyway)));
                left.AddRange(result!.Log);
                return result;
            }
            var files = (await PutBack(null)).Files;
            if (Own(files.Lost) is { Count: > 0 } lost)
                left.Insert(0, InterfaceLocalization.Text("Ui.GameUpdate.Lost", Names(lost)));
            if (Own(files.Changed) is { Count: > 0 } changed && AppMessageBox.Show(owner, InterfaceLocalization.Text("Ui.GameUpdate.ConfirmChanged", Names(changed)),
                    "OpenSix", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await PutBack(changed);
            if (left.Count > 0)
                AppMessageBox.Show(owner, string.Join("\n\n", left.Distinct()), "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (IsGta6ChangeError(e))
        {
            AppMessageBox.Show(owner, e.Message, "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            RefreshAfterExternalChange();
        }
        return gta6Update is { Own: 0 };
    }
}
