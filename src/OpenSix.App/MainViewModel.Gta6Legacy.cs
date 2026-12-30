using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App;

/// <summary>
/// Legacy "mods" folders, which have full copies of GTA VI's archives as OpenSix made them before 0.10: a banner, and a window
/// that converts them to do without (<see cref="Gta6LegacyCopies"/>).
/// </summary>
public sealed partial class MainViewModel
{
    public ICommand LegacyCopiesCommand { get; private set; } = null!;

    /// <summary>What the banner speaks of: how much the copies take that can be converted, and the old ones once that was done.</summary>
    sealed record Gta6LegacyState(long Copies, long Old);

    Gta6LegacyState? gta6Legacy;

    void InitializeGta6Legacy() =>
        LegacyCopiesCommand = new RelayCommand(ShowLegacyCopies, () => Mods is { LoadedByRunner: true } && KeyStore.Rpf9 != null && !IsBusy);

    static Gta6LegacyState? ReadGta6LegacyState(ModsFolder mods)
    {
        try
        {
            return new(Gta6LegacyCopies.Find(mods.GameRoot, mods.Root).Where(copy => Gta6LegacyCopies.ProblemOf(mods.GameRoot, mods.Root, copy) == Gta6LegacyProblem.None).Sum(copy => copy.Length),
                Gta6LegacyCopies.Waiting(mods.Root).Sum(copy => copy.Length));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            System.Diagnostics.Trace.WriteLine($"The Legacy copies in the GTA VI mods folder could not be read: {error.Message}");
            return null;
        }
    }

    Notification? Gta6LegacyNotification(ModsFolder mods)
    {
        if (gta6Legacy is not { } legacy || legacy.Copies + legacy.Old == 0 || KeyStore.Rpf9 == null || settings.Gta6LegacyNotNow.Contains(mods.Root, StringComparer.OrdinalIgnoreCase))
            return null;
        var notNow = new NotificationAction(InterfaceLocalization.Text("Ui.Legacy.NotNow"), () =>
        {
            settings.Gta6LegacyNotNow.Add(mods.Root);
            settings.Save();
            UpdateNotifications();
        });
        return legacy.Old > 0
            ? new Notification(InterfaceLocalization.Text("Ui.Legacy.OldTitle"), InterfaceLocalization.Text("Ui.Legacy.OldText", FileTypes.FormatSize(legacy.Old)), InfoBlue,
                new NotificationAction(InterfaceLocalization.Text("Ui.Legacy.ShowOld"), ShowLegacyCopies), notNow)
            : new Notification(InterfaceLocalization.Text("Ui.Legacy.FolderTitle"), InterfaceLocalization.Text("Ui.Legacy.FolderText", FileTypes.FormatSize(legacy.Copies)), InfoBlue,
                new NotificationAction(InterfaceLocalization.Text("Ui.Legacy.Convert"), ShowLegacyCopies), notNow);
    }

    /// <summary>Tools > Legacy mods folder (one window).</summary>
    void ShowLegacyCopies()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return;
        var window = Application.Current.Windows.OfType<Tools.LegacyCopiesWindow>().FirstOrDefault(open => open.IsFor(mods));
        if (window == null)
        {
            window = new Tools.LegacyCopiesWindow(this, mods) { Owner = Application.Current.MainWindow };
            window.Show();
        }
        window.Activate();
    }

    /// <summary>Told when the window has changed the "mods" folder: the banner speaks of it again.</summary>
    internal Task LegacyCopiesChanged(ModsFolder mods)
    {
        if (settings.Gta6LegacyNotNow.RemoveAll(folder => folder.Equals(mods.Root, StringComparison.OrdinalIgnoreCase)) > 0)
            settings.Save();
        return RefreshGta6RunnerStateAsync();
    }
}
