using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// The files of GTA VI's archives and the textures of its databases that the user changed (<see cref="Gta6ModsEdits.Users(string)"/>,
/// <see cref="Gta6TextureEdits.Users"/>): to take back, to go to, and to put in again once the game's files have changed.
/// </summary>
public partial class ChangedFilesWindow : Window
{
    readonly MainViewModel main;
    readonly ModsFolder mods;

    sealed record Row(string Name, string Place, DateTime? When, bool Waits)
    {
        /// <summary>The file of an archive that it is, or else</summary>
        public Gta6ModsEdit? File { get; init; }
        /// <summary>the texture.</summary>
        public Gta6TextureEdit? Texture { get; init; }
        public string Made { get; } = When?.ToString("g", CultureInfo.CurrentUICulture) ?? "";
        public Visibility WaitsVisibility { get; } = Waits ? Visibility.Visible : Visibility.Collapsed;

        // What screen readers call the row.
        public override string ToString() => Name;
    }

    public ChangedFilesWindow(MainViewModel main, ModsFolder mods)
    {
        InitializeComponent();
        this.main = main;
        this.mods = mods;
        Activated += (_, _) => Reload();
    }

    internal bool IsFor(ModsFolder folder) => string.Equals(folder.Root, mods.Root, StringComparison.OrdinalIgnoreCase);

    static Row RowOf(Gta6ModsEdit edit) => new(Path.GetFileName(edit.Name),
        Path.Combine(Gta6ModsEdits.ArchiveOf(edit.Archive), Path.GetDirectoryName(edit.Path ?? edit.Name) ?? "").Replace('/', '\\'), edit.Made, edit.Waits) { File = edit };

    Row RowOf(Gta6TextureEdit edit) => new(KeyStore.Rpf9Names?.Find(edit.Hash) ?? edit.Texture, edit.Database, edit.Made, edit.Waits) { Texture = edit };

    List<Row> Selected => [.. Files.SelectedItems.Cast<Row>()];

    /// <summary>Reads the list again (Replace and other windows change it), keeping the selection.</summary>
    void Reload()
    {
        var selected = Selected.Select(row => (row.Place, row.Name)).ToHashSet();
        List<Row> rows = [];
        try
        {
            rows = [.. Gta6ModsEdits.Users(mods.Root).Select(RowOf).Concat(Gta6TextureEdits.Users(mods.Root).Select(RowOf)).OrderByDescending(row => row.Waits).ThenByDescending(row => row.When)];
            Status.Text = rows.Count == 0 ? "" : InterfaceLocalization.Text("Ui.ChangedFiles.Count", rows.Count);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Status.Text = e.Message;
        }
        Files.ItemsSource = rows;
        foreach (var row in rows.Where(row => selected.Contains((row.Place, row.Name))))
            Files.SelectedItems.Add(row);
        UpdateButtons();
    }

    void UpdateButtons()
    {
        RestoreButton.IsEnabled = Files.SelectedItems.Count > 0;
        RestoreAllButton.IsEnabled = Files.Items.Count > 0;
        // (Where one that waits would be in the game now isn't known yet.)
        ShowButton.IsEnabled = Selected is [{ Waits: false }];
        PutBackButton.Visibility = Files.Items.Cast<Row>().Any(row => row.Waits) ? Visibility.Visible : Visibility.Collapsed;
    }

    void Files_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    void Files_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && Files.ContainerFromElement(source) is ListBoxItem)
            Show_Click(sender, e);
    }

    async void Restore_Click(object sender, RoutedEventArgs e) => await Restore(Selected);

    async void RestoreAll_Click(object sender, RoutedEventArgs e) => await Restore([.. Files.Items.Cast<Row>()]);

    async Task Restore(IReadOnlyList<Row> rows)
    {
        if (rows.Count == 0 || !main.ConfirmRestore(this, [.. rows.Select(row => row.Name)]))
            return;
        IsEnabled = false;
        bool restored = await main.RestoreGta6Files(this, [.. rows.Select(row => row.File).OfType<Gta6ModsEdit>()], [.. rows.Select(row => row.Texture).OfType<Gta6TextureEdit>()]);
        IsEnabled = true;
        Reload();
        if (restored)
            Status.Text = rows.Count == 1 ? InterfaceLocalization.Text("Ui.Edit.Restored", rows[0].Name) : InterfaceLocalization.Text("Ui.Edit.RestoredMany", rows.Count);
    }

    void Show_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not [{ Waits: false } row])
            return;
        // (Now, not when the main window comes to the front: that would take the selection away again.)
        main.RefreshGta6Changes();
        if (!(row.File is { } file ? main.RevealGta6File(file) : main.RevealGta6Textures(row.Texture!)))
            Status.Text = InterfaceLocalization.Text("Ui.ChangedFiles.NotFound", row.Name);
    }

    async void PutBack_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        bool done = await main.PutBackGta6Changes(this);
        IsEnabled = true;
        Reload();
        if (done)
            Status.Text = InterfaceLocalization.Text("Ui.GameUpdate.Done");
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
