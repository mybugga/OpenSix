using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// The Legacy copies of a GTA VI "mods" folder: converts it to do without them, and then deletes the old copies or goes back to
/// them (<see cref="Gta6LegacyCopies"/>).
/// </summary>
public partial class LegacyCopiesWindow : Window
{
    readonly MainViewModel main;
    readonly ModsFolder mods;
    readonly ToolJob job;
    Contents contents = new([], []);

    /// <summary>What the "mods" folder has: Legacy copies, and old ones that are kept since it was converted.</summary>
    sealed record Contents(IReadOnlyList<(Gta6LegacyCopy Copy, Gta6LegacyProblem Problem, IReadOnlyList<string> Mods)> Copies, IReadOnlyList<(string Name, long Length)> Old)
    {
        public bool CanConvert => Old.Count == 0 && Copies.Any(copy => copy.Problem == Gta6LegacyProblem.None);
    }

    sealed record Row(string Name, string Size, string State, string Details)
    {
        public Visibility StateVisibility => State.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public Visibility DetailsVisibility => Details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        // What screen readers call the row.
        public override string ToString() => Name;
    }

    public LegacyCopiesWindow(MainViewModel main, ModsFolder mods)
    {
        InitializeComponent();
        this.main = main;
        this.mods = mods;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, busy =>
        {
            CancelButton.IsEnabled = busy;
            UpdateButtons();
        }) { NoLongerCancellable = () => CancelButton.IsEnabled = false };
        Loaded += async (_, _) => await Reload();
    }

    internal bool IsFor(ModsFolder folder) => string.Equals(folder.Root, mods.Root, StringComparison.OrdinalIgnoreCase);

    async Task Reload()
    {
        string game = mods.GameRoot, root = mods.Root;
        var keys = KeyStore.RequireRpf9();
        try
        {
            contents = await Task.Run(() => new Contents([.. Gta6LegacyCopies.Find(game, root).Select(copy => (copy, Gta6LegacyCopies.ProblemOf(game, root, copy), Gta6LegacyCopies.ModsIn(game, root, keys, copy)))],
                Gta6LegacyCopies.Waiting(root)));
            Status.Text = contents.Copies.Count + contents.Old.Count == 0 ? "" : InterfaceLocalization.Text(contents.Old.Count > 0 ? "Ui.Legacy.OldTotal" : "Ui.Legacy.Total",
                FileTypes.FormatSize(contents.Old.Count > 0 ? contents.Old.Sum(copy => copy.Length) : contents.Copies.Sum(copy => copy.Copy.Length)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            contents = new([], []);
            Status.Text = e.Message;
        }
        Intro.Text = InterfaceLocalization.Text(contents.Old.Count > 0 ? "Ui.Legacy.OldIntro" : "Ui.Legacy.Intro")
            + (contents.Copies.Any(copy => copy.Problem != Gta6LegacyProblem.None) ? "\n\n" + InterfaceLocalization.Text("Ui.Legacy.StaysIntro") : "");
        Copies.ItemsSource = contents.Copies.Select(copy => new Row(copy.Copy.Name, FileTypes.FormatSize(copy.Copy.Length), copy.Problem switch
        {
            Gta6LegacyProblem.Damaged => InterfaceLocalization.Text("Ui.Legacy.Damaged"),
            Gta6LegacyProblem.AnotherVersion => InterfaceLocalization.Text("Ui.Legacy.AnotherVersion"),
            Gta6LegacyProblem.ChangedTable => InterfaceLocalization.Text("Ui.Legacy.ChangedTable"),
            _ => "",
        }, string.Join(", ", copy.Mods))).Concat(contents.Old.Select(copy => new Row(copy.Name, FileTypes.FormatSize(copy.Length), "", InterfaceLocalization.Text("Ui.Legacy.OldCopy")))).ToList();
        UpdateButtons();
    }

    void UpdateButtons()
    {
        ConvertButton.IsEnabled = !job.IsRunning && contents.CanConvert;
        DeleteButton.IsEnabled = GoBackButton.IsEnabled = !job.IsRunning && contents.Old.Count > 0;
    }

    async void Convert_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<string> log = [];
        var keys = KeyStore.RequireRpf9();
        if (!await Change("Ui.Legacy.Converting", "Ui.Legacy.Converted", (progress, cancellation) => log = Gta6LegacyCopies.Convert(mods.GameRoot, mods.Root, keys, progress, cancellation)))
            return;
        job.WriteAll(log);
        // (It says which mods to install again.)
        LogToggle.IsChecked |= contents.Copies.Count > 0;
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        string names = string.Join("\n", contents.Old.Select(copy => $"{copy.Name} ({FileTypes.FormatSize(copy.Length)})"));
        if (AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Legacy.ConfirmDelete", names), Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            await Change("Ui.Legacy.Deleting", "Ui.Legacy.Deleted", (_, _) => Gta6LegacyCopies.DeleteOld(mods.Root));
    }

    async void GoBack_Click(object sender, RoutedEventArgs e)
    {
        if (AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Legacy.ConfirmGoBack"), Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await Change("Ui.Legacy.GoingBack", "Ui.Legacy.WentBack", (_, _) => Gta6LegacyCopies.GoBack(mods.GameRoot, mods.Root));
    }

    // Changes the "mods" folder while nothing is installed into it and no archive in it is open here.
    async Task<bool> Change(string message, string done, Action<IProgress<Gta6ImportProgress>, CancellationToken> work)
    {
        using var lockObject = PackageInstallerWindow.LockInstaller(PackageInstallerWindow.Gta6LockId);
        if (lockObject == null || !main.TryBeginPackageInstallation())
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text(lockObject == null ? "Ui.Package.OtherInstall" : "Ui.Package.Busy"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        bool changed;
        try
        {
            main.ReleaseAllArchives();
            changed = await job.Run(InterfaceLocalization.Text(message), (progress, cancellation) => Task.Run(() => work(progress, cancellation), CancellationToken.None));
        }
        finally
        {
            main.EndPackageInstallation();
        }
        if (!changed)
            return false;
        await main.LegacyCopiesChanged(mods);
        await Reload();
        Status.Text = InterfaceLocalization.Text(done);
        return true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        job.Cancel();
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        e.Cancel = job.IsRunning;
        job.Cancel();
    }
}
