using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using OpenSix.Core.Packages;

namespace OpenSix.App.Tools;

/// <summary>
/// Makes GTA VI mod packages (.o6mod) for authors: the package's details, icon and licence, its items (ped and vehicle packs,
/// replacements, textures, animations, ASI plugins), a check against the author's own game, and the package written with
/// <see cref="Gta6ModPackageWriter"/>. The work saves as a package project, a folder laid out as the package is, which
/// reopens here and builds with <c>opensix gta6 package-build</c> too.
/// </summary>
public partial class PackageBuilderWindow : Window
{
    readonly MainViewModel main;
    readonly GameInstallation game;
    readonly ModsFolder? mods;
    readonly ObservableCollection<PackageBuilderItem> items = [];
    string id = "";
    string? icon, gameBuild, minOpenSix, projectFolder;
    // The mod loader that the author asks for, when it is newer than the one the items need.
    Version? askedLoader;
    bool busy, changed, filling;

    public PackageBuilderWindow(MainViewModel main, GameInstallation game, ModsFolder? mods)
    {
        InitializeComponent();
        this.main = main;
        this.game = game;
        this.mods = mods;
        Items.ItemsSource = items;
        items.CollectionChanged += (_, _) =>
        {
            MarkChanged();
            ShowLoader();
        };
        foreach (string type in PackageItemDialog.Types)
        {
            var entry = new MenuItem { Header = InterfaceLocalization.Text($"Ui.PackageBuilder.Add.{type}"), Tag = type };
            entry.Click += (_, _) => AddItem(type);
            AddMenu.Items.Add(entry);
        }
        Fill(new Gta6ModPackageManifest { Id = Guid.NewGuid().ToString("D"), Version = "1.0" }, null, null, null);
    }

    // ------------------------------------------------------------------ the package

    void Fill(Gta6ModPackageManifest manifest, IEnumerable<PackageBuilderItem>? withItems, string? iconFile, string? licence)
    {
        filling = true;
        id = manifest.Id;
        gameBuild = manifest.GameBuild;
        minOpenSix = manifest.MinOpenSix;
        askedLoader = Gta6LoaderNeeds.Read(manifest.MinModLoader);
        NameBox.Text = manifest.Name;
        VersionBox.Text = manifest.Version;
        AuthorBox.Text = manifest.Author;
        AuthorLinkBox.Text = manifest.AuthorLink ?? "";
        DescriptionBox.Text = manifest.Description ?? "";
        IdBox.Text = id;
        LicenceBox.Text = licence ?? "";
        SetIcon(iconFile);
        items.Clear();
        foreach (var item in withItems ?? [])
            items.Add(item);
        CheckRows.Children.Clear();
        filling = false;
        ShowLoader();
        changed = false;
    }

    /// <summary>Shows the oldest mod loader the package works with, and because of what.</summary>
    void ShowLoader()
    {
        if (filling)
            return;
        var need = Gta6LoaderNeeds.Of(items.Select(item => item.Item), file => items.Select(item => item.Sources.GetValueOrDefault(file)).FirstOrDefault(source => source != null));
        if (need != null && askedLoader <= need.Version)
            askedLoader = null;
        LoaderBox.Text = (askedLoader ?? need?.Version)?.ToString() ?? "";
        string because = need == null ? "" : need.Together > 1 ? InterfaceLocalization.Text("Ui.PackageBuilder.Loader.Effects", need.Together)
            : items.First(item => ReferenceEquals(item.Item, need.Item)).Label;
        LoaderReason.Text = need == null ? InterfaceLocalization.Text("Ui.PackageBuilder.Loader.NoItems")
            : askedLoader == null ? InterfaceLocalization.Text("Ui.PackageBuilder.Loader.Needed", because)
            : InterfaceLocalization.Text("Ui.PackageBuilder.Loader.Asked", need.Version, because);
    }

    // Another version once it is written: the items' own when it is empty or older than that, and what it was when it is none.
    void Loader_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var before = askedLoader;
        string written = LoaderBox.Text.Trim();
        askedLoader = written.Length == 0 ? null : Gta6LoaderNeeds.Read(written) ?? before;
        ShowLoader();
        if (askedLoader != before)
            MarkChanged();
    }

    void MarkChanged()
    {
        if (!filling)
            changed = true;
    }

    void Field_Changed(object sender, TextChangedEventArgs e) => MarkChanged();

    static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    Gta6ModPackageManifest Manifest() => new()
    {
        Id = id,
        Name = NameBox.Text.Trim(),
        Version = VersionBox.Text.Trim(),
        Author = AuthorBox.Text.Trim(),
        AuthorLink = Optional(AuthorLinkBox.Text),
        Description = Optional(DescriptionBox.Text),
        GameBuild = gameBuild,
        MinOpenSix = minOpenSix,
        MinModLoader = askedLoader?.ToString(),
        Items = [.. items.Select(item => item.Item)],
    };

    /// <summary>Every file the package holds (path in the package -> file on disk), the licence written to a file of its own.</summary>
    Dictionary<string, string> PackageFiles(string workFolder)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, source) in items.SelectMany(item => item.Sources))
            files[file] = source;
        if (icon != null)
            files[Gta6ModPackage.IconEntry] = icon;
        if (Optional(LicenceBox.Text) != null)
        {
            Directory.CreateDirectory(workFolder);
            string licence = Path.Combine(workFolder, Gta6ModPackage.LicenceEntry);
            File.WriteAllText(licence, LicenceBox.Text.Trim() + Environment.NewLine, new UTF8Encoding(true));
            files[Gta6ModPackage.LicenceEntry] = licence;
        }
        return files;
    }

    static string WorkFolder() => Path.Combine(Path.GetTempPath(), "OpenSix", "PackageBuilder", Guid.NewGuid().ToString("N"));

    void SetIcon(string? file)
    {
        icon = file;
        IconPreview.Source = file != null && File.Exists(file) ? PackageInstallerWindow.Gta6PackageIcon(TryRead(file)) : null;
        IconPlaceholder.Visibility = IconPreview.Source == null ? Visibility.Visible : Visibility.Collapsed;
        RemoveIconButton.IsEnabled = file != null;
    }

    static byte[]? TryRead(string file)
    {
        try
        {
            return File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    void ChooseIcon_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = InterfaceLocalization.Text("Ui.PackageBuilder.ChooseIconTitle"), Filter = "PNG (*.png)|*.png" };
        if (dialog.ShowDialog(this) != true)
            return;
        if (PackageInstallerWindow.Gta6PackageIcon(TryRead(dialog.FileName)) == null)
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.PackageBuilder.BadIcon", dialog.FileName), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetIcon(dialog.FileName);
        MarkChanged();
    }

    void RemoveIcon_Click(object sender, RoutedEventArgs e)
    {
        SetIcon(null);
        MarkChanged();
    }

    // ------------------------------------------------------------------ items

    /// <summary>Adds a ped, clothing, vehicle, prop or weapon pack (as the porters' Add to package does).</summary>
    internal void AddPack(string file)
    {
        string path = PackagePath(file, new Dictionary<string, string>(), null);
        Gta6ModPackageItem item = Path.GetExtension(file).ToLowerInvariant() switch
        {
            Gta6ModelPack.Extension => new Gta6PackagePedItem(path, Gta6ModelPack.IsClothes(file) ? true : null),
            Gta6ObjectPack.Extension => new Gta6PackagePropItem(path),
            Gta6WeaponPack.Extension => new Gta6PackageWeaponItem(path),
            _ => new Gta6PackageVehicleItem(path),
        };
        items.Add(new PackageBuilderItem(item, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [path] = file }));
        Items.SelectedIndex = items.Count - 1;
        Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.Added", Path.GetFileName(file));
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        AddMenu.PlacementTarget = AddButton;
        AddMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        AddMenu.IsOpen = true;
    }

    void AddItem(string type)
    {
        if (PackageItemDialog.Edit(this, type, null, (file, taken) => PackagePath(file, taken, null)) is not { } item)
            return;
        items.Add(item);
        Items.SelectedIndex = items.Count - 1;
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is not PackageBuilderItem old || !PackageItemDialog.Types.Contains(old.Kind))
            return;
        if (PackageItemDialog.Edit(this, old.Kind, old, (file, taken) => PackagePath(file, taken, old)) is not { } item)
            return;
        int at = items.IndexOf(old);
        items[at] = item;
        Items.SelectedIndex = at;
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is PackageBuilderItem item)
            items.Remove(item);
    }

    void Items_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    void Items_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EditButton.IsEnabled)
            Edit_Click(sender, e);
    }

    void UpdateButtons()
    {
        var item = Items.SelectedItem as PackageBuilderItem;
        EditButton.IsEnabled = !busy && item != null && PackageItemDialog.Types.Contains(item.Item.Type);
        RemoveButton.IsEnabled = !busy && item != null;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a file goes in the package: the path it has already when the package holds it, else <c>content/</c> under its
    /// own name (ASI plugins are installed under it), in a numbered folder when another file has that name.
    /// </summary>
    string PackagePath(string file, IReadOnlyDictionary<string, string> taken, PackageBuilderItem? editing)
    {
        var used = items.Where(item => item != editing).SelectMany(item => item.Sources).Concat(taken).ToList();
        foreach (var (path, source) in used.Concat(editing?.Sources ?? new Dictionary<string, string>()))
            if (SamePath(source, file) && !used.Any(other => other.Key.Equals(path, StringComparison.OrdinalIgnoreCase) && !SamePath(other.Value, file)))
                return path;
        string name = Path.GetFileName(file);
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? Gta6ModPackage.ContentFolder + name : $"{Gta6ModPackage.ContentFolder}{n}/{name}";
            if (!used.Any(other => other.Key.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
    }

    // ------------------------------------------------------------------ check, save, try

    /// <summary>Runs <paramref name="work"/> off the interface thread with the window busy; false (after saying why) when it failed.</summary>
    async Task<bool> Run(string message, Func<Task> work)
    {
        if (busy)
            return false;
        busy = true;
        Form.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Status.Text = message;
        UpdateButtons();
        try
        {
            await work();
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            Status.Text = e.Message;
            AppMessageBox.Show(this, e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            busy = false;
            Form.IsEnabled = true;
            Progress.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    // The manifest's problems in the check list; true when there are none.
    bool ShowProblems(Gta6ModPackageManifest manifest, IReadOnlyDictionary<string, string> files)
    {
        var problems = manifest.Validate(file => files.TryGetValue(file, out var source) && File.Exists(source));
        CheckRows.Children.Clear();
        foreach (string problem in problems)
            CheckRows.Children.Add(CheckRow(problem, "AppErrorTextBrush"));
        if (problems.Count > 0)
            Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.HasProblems", problems.Count);
        return problems.Count == 0;
    }

    static TextBlock CheckRow(string text, string brush)
    {
        var row = new TextBlock { Text = "•  " + text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
        row.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return row;
    }

    // Writes the package to a file of the builder's own; null when the manifest has problems (shown in the check list).
    async Task<string?> WriteTemporary()
    {
        var manifest = Manifest();
        string work = WorkFolder();
        var files = PackageFiles(work);
        if (!ShowProblems(manifest, files))
            return null;
        string name = string.Concat(manifest.Name.Split(Path.GetInvalidFileNameChars())).Trim();
        string output = Path.Combine(work, (name.Length > 0 ? name : "package") + Gta6ModPackage.Extension);
        return await Run(InterfaceLocalization.Text("Ui.PackageBuilder.Writing"), () => Task.Run(() => Gta6ModPackageWriter.Write(output, manifest, files)))
            ? output : null;
    }

    async void Validate_Click(object sender, RoutedEventArgs e)
    {
        if (await WriteTemporary() is not { } package)
            return;
        Gta6PackageCheck? check = null;
        var keys = KeyStore.Rpf9;
        bool ran = mods == null || await Run(InterfaceLocalization.Text("Ui.PackageBuilder.Checking"), () => Task.Run(() =>
        {
            using var opened = Gta6ModPackage.Open(package);
            check = Gta6PackageInstaller.Check(opened, mods, keys);
        }));
        TryDelete(Path.GetDirectoryName(package)!);
        if (!ran)
            return;
        CheckRows.Children.Clear();
        if (check == null)
        {
            CheckRows.Children.Add(CheckRow(InterfaceLocalization.Text("Ui.PackageBuilder.ValidOnly"), "AppMutedTextBrush"));
            Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.ValidOnly");
            return;
        }
        foreach (string problem in check.Problems)
            CheckRows.Children.Add(CheckRow(problem, "AppErrorTextBrush"));
        foreach (string warning in check.Warnings)
            CheckRows.Children.Add(CheckRow(warning, "AppWarningTextBrush"));
        if (CheckRows.Children.Count == 0)
            CheckRows.Children.Add(CheckRow(InterfaceLocalization.Text("Ui.PackageBuilder.NoProblems"), "AppMutedTextBrush"));
        Status.Text = check.CanInstall
            ? InterfaceLocalization.Text("Ui.PackageBuilder.CheckPassed")
            : InterfaceLocalization.Text("Ui.PackageBuilder.CheckFailed", check.Problems.Count);
    }

    static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    async void SavePackage_Click(object sender, RoutedEventArgs e)
    {
        var manifest = Manifest();
        string work = WorkFolder();
        var files = PackageFiles(work);
        if (!ShowProblems(manifest, files))
            return;
        string name = string.Concat(manifest.Name.Split(Path.GetInvalidFileNameChars())).Trim();
        var dialog = new SaveFileDialog
        {
            Title = InterfaceLocalization.Text("Ui.PackageBuilder.SavePackageTitle"),
            Filter = InterfaceLocalization.Text("Ui.Package.Filter"),
            FileName = (name.Length > 0 ? name : "package") + Gta6ModPackage.Extension,
            InitialDirectory = projectFolder != null ? Path.GetDirectoryName(projectFolder) : "",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        string output = dialog.FileName;
        if (await Run(InterfaceLocalization.Text("Ui.PackageBuilder.Writing"), () => Task.Run(() => Gta6ModPackageWriter.Write(output, manifest, files))))
            Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.Saved", output);
        TryDelete(work);
    }

    async void OpenInInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (await WriteTemporary() is not { } package)
            return;
        main.OpenPackage(package);
        Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.InInstaller");
    }

    // ------------------------------------------------------------------ projects

    bool MayDiscard() => !changed || AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.PackageBuilder.Discard"), Title,
        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    void New_Click(object sender, RoutedEventArgs e)
    {
        if (!MayDiscard())
            return;
        projectFolder = null;
        Fill(new Gta6ModPackageManifest { Id = Guid.NewGuid().ToString("D"), Version = "1.0" }, null, null, null);
        Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.Ready");
    }

    void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (!MayDiscard())
            return;
        var dialog = new OpenFileDialog { Title = InterfaceLocalization.Text("Ui.PackageBuilder.OpenProjectTitle"), Filter = InterfaceLocalization.Text("Ui.PackageBuilder.ProjectFilter") };
        if (dialog.ShowDialog(this) == true)
            OpenProject(dialog.FileName);
    }

    internal void OpenProject(string manifestFile)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifestFile))!;
        try
        {
            var manifest = Gta6ModPackage.ReadManifest(File.ReadAllBytes(manifestFile), Path.GetFileName(manifestFile));
            var loaded = manifest.Items.Select(item => new PackageBuilderItem(item, item.PackageFiles().Where(file => !string.IsNullOrWhiteSpace(file))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(file => file, file => Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar)), StringComparer.OrdinalIgnoreCase))).ToList();
            string iconFile = Path.Combine(folder, Gta6ModPackage.IconEntry), licenceFile = Path.Combine(folder, Gta6ModPackage.LicenceEntry);
            string? licence = File.Exists(licenceFile) ? OivPackage.DecodeText(File.ReadAllBytes(licenceFile)).Trim() : null;
            if (!Guid.TryParseExact(manifest.Id, "D", out _))
                manifest.Id = Guid.NewGuid().ToString("D");
            projectFolder = folder;
            Fill(manifest, loaded, File.Exists(iconFile) ? iconFile : null, licence);
            Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.Opened", folder);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    async void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = InterfaceLocalization.Text("Ui.PackageBuilder.SaveProjectTitle"), InitialDirectory = projectFolder ?? "" };
        if (dialog.ShowDialog(this) != true)
            return;
        string folder = dialog.FolderName;
        var manifest = Manifest();
        var current = items.ToList();
        string? iconFile = icon, licence = Optional(LicenceBox.Text);
        List<PackageBuilderItem>? saved = null;
        if (!await Run(InterfaceLocalization.Text("Ui.PackageBuilder.SavingProject"), () => Task.Run(() => saved = SaveProject(folder, manifest, current, iconFile, licence))))
            return;
        projectFolder = folder;
        filling = true;
        items.Clear();
        foreach (var item in saved!)
            items.Add(item);
        filling = false;
        if (iconFile != null)
            SetIcon(Path.Combine(folder, Gta6ModPackage.IconEntry));
        changed = false;
        Status.Text = InterfaceLocalization.Text("Ui.PackageBuilder.ProjectSaved", folder);
    }

    /// <summary>
    /// Writes a project: package.json, icon.png and licence.txt (each removed when the package has none) and every item file
    /// at its package path. Gives the items with their files in the project.
    /// </summary>
    static List<PackageBuilderItem> SaveProject(string folder, Gta6ModPackageManifest manifest, IReadOnlyList<PackageBuilderItem> items, string? icon, string? licence)
    {
        string Place(string file) => Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
        void Copy(string source, string target)
        {
            if (SamePath(source, target))
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        Directory.CreateDirectory(folder);
        var saved = new List<PackageBuilderItem>();
        foreach (var item in items)
        {
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, source) in item.Sources)
            {
                Copy(source, Place(file));
                sources[file] = Place(file);
            }
            saved.Add(item with { Sources = sources });
        }
        string iconTarget = Place(Gta6ModPackage.IconEntry), licenceTarget = Place(Gta6ModPackage.LicenceEntry);
        if (icon != null)
            Copy(icon, iconTarget);
        else if (File.Exists(iconTarget))
            File.Delete(iconTarget);
        if (licence != null)
            File.WriteAllText(licenceTarget, licence + Environment.NewLine, new UTF8Encoding(true));
        else if (File.Exists(licenceTarget))
            File.Delete(licenceTarget);
        File.WriteAllText(Place(Gta6ModPackage.ManifestEntry), JsonSerializer.Serialize(manifest, Gta6PortOptions.Json));
        return saved;
    }

    // ------------------------------------------------------------------ window

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e) => e.Cancel = busy || !MayDiscard();
}
