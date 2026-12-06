using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static readonly LegacyArchiveFormat[] IvArchiveFormats = [LegacyArchiveFormat.Img3, LegacyArchiveFormat.Rpf2, LegacyArchiveFormat.Rpf3];
    static readonly LegacyArchiveFormat[] PayneArchiveFormats = [LegacyArchiveFormat.Rpf4];

    LegacyArchiveFormat[] LegacyArchiveFormats => Game?.Kind == GameKind.MaxPayne3 ? PayneArchiveFormats : IvArchiveFormats;

    static LegacyArchiveNode? LegacyArchiveAt(BrowserNode? node) =>
        node?.Ancestors().Prepend(node).OfType<BrowserArchiveNode>().FirstOrDefault() as LegacyArchiveNode;

    bool IsLegacyEditLocation(BrowserNode? node) => LegacyArchives != null &&
        node is { IsContainer: true, LoadError: null } && LegacyArchiveAt(node) is { IsOpen: true };

    static BrowserNode LegacyAdditionTarget(BrowserNode location) =>
        LegacyArchiveAt(location) is { LoadedFormat: LegacyArchiveFormat.Img3 } img ? img : location;

    internal async Task<bool> EditLegacyArchive(BrowserNode location, string failure, Func<LegacyArchiveEditPath, IReadOnlyList<string>?> change,
        Action<Exception>? onError = null)
    {
        if (!IsEditMode || IsBusy || LegacyArchives is not { } session || TopEditableArchive(location) is not LegacyArchiveNode top)
            return false;

        string path = location.DisplayPath;
        IReadOnlyList<string>? select = null;
        string? nameWarning = null;
        bool ok = false;
        IsBusy = true;
        try
        {
            top.CloseDetachedArchives();
            (select, nameWarning) = await Task.Run(() => session.Update(path, change));
            ok = true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (onError != null)
                onError(e);
            else
                AppMessageBox.Show(Application.Current.MainWindow, $"{failure}\n\n{e.Message}", "OpenSix", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ReloadArchive(top, path, select);
        }
        if (nameWarning != null)
            StatusMessage = "Archive saved. The learned archive names could not be saved locally. " + nameWarning;
        return ok;
    }

    static IReadOnlyList<string> ImportLegacyDiskPaths(LegacyArchiveEditPath edit, IReadOnlyList<string> paths, bool includeDroppedFolders)
    {
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in GroupByVolume(paths))
        {
            foreach (var (source, relative) in DiskImportPaths.Expand(group, includeDroppedFolders))
            {
                if (edit.Format == LegacyArchiveFormat.Img3)
                {
                    if (File.Exists(source))
                        added.Add(edit.AddFile(Path.GetFileName(source), source));
                    continue;
                }
                if (Directory.Exists(source))
                {
                    added.Add(CreateLegacyDirectories(edit, relative));
                    continue;
                }
                string? parent = Path.GetDirectoryName(relative);
                if (!string.IsNullOrEmpty(parent))
                    added.Add(CreateLegacyDirectories(edit, parent));
                string name = edit.AddFile(relative, source);
                if (string.IsNullOrEmpty(parent))
                    added.Add(name);
            }
        }
        return added.ToList();
    }

    static string CreateLegacyDirectories(LegacyArchiveEditPath edit, string relative)
    {
        string soFar = "";
        string? first = null;
        foreach (string directory in relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            soFar = Path.Combine(soFar, directory);
            string name = edit.CreateFolder(soFar);
            first ??= name;
        }
        return first ?? throw new ArgumentException("Choose a folder name.", nameof(relative));
    }

    static string ArchiveExtension(LegacyArchiveFormat format) => format == LegacyArchiveFormat.Img3 ? ".img" : ".rpf";

    static string ArchiveFormatLabel(LegacyArchiveFormat format) => format.ToString().ToUpperInvariant();

    (string Name, LegacyArchiveFormat Format)? PromptForLegacyArchive(Window owner)
    {
        var formats = LegacyArchiveFormats;
        if (formats.Length == 1)
        {
            string? name = Viewers.Prompt.Show(owner, "Creating new archive", "Enter name:", "new" + ArchiveExtension(formats[0]));
            return name == null ? null : (name, formats[0]);
        }

        var choice = new ComboBox { ItemsSource = formats.Select(ArchiveFormatLabel), SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 12) };
        var nameBox = new TextBox { Text = "new.img", MinWidth = 320, Margin = new Thickness(0, 6, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var window = new Window
        {
            Owner = owner,
            Title = "Creating new archive",
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(16), Children =
                { new TextBlock { Text = "Format" }, choice, new TextBlock { Text = "Archive name" }, nameBox, buttons } },
        };
        window.SetResourceReference(Window.BackgroundProperty, "AppWindowBrush");
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex >= 0 && Path.GetExtension(nameBox.Text).ToLowerInvariant() is (".img" or ".rpf"))
                nameBox.Text = Path.ChangeExtension(nameBox.Text, ArchiveExtension(formats[choice.SelectedIndex]));
        };
        return window.ShowDialog() == true ? (nameBox.Text, formats[choice.SelectedIndex]) : null;
    }

    void CreateLegacyArchiveOnDisk(LegacyArchiveSession session)
    {
        var formats = LegacyArchiveFormats;
        var dialog = new SaveFileDialog
        {
            Title = "Create archive",
            Filter = string.Join('|', formats.Select(format => $"{ArchiveFormatLabel(format)} archive (*{ArchiveExtension(format)})|*{ArchiveExtension(format)}")),
            FileName = "new",
            AddExtension = true,
            OverwritePrompt = false,
        };
        var owner = Application.Current.MainWindow;
        if (dialog.ShowDialog(owner) != true)
            return;
        var chosen = formats[dialog.FilterIndex - 1];
        string folder = Path.GetDirectoryName(dialog.FileName)!;
        string? name = NormalizeArchiveName(Path.GetFileName(dialog.FileName), ArchiveExtension(chosen), replaceArchiveExtension: true);
        if (name == null)
            return;
        string path = Path.Combine(folder, name);
        bool exists = File.Exists(path);
        if (exists && AppMessageBox.Show(owner, $"Replace {name}?", "Create archive", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            CreateLegacyDiskArchive(session, path, chosen, exists);
            SetEditMode(true, ask: false);
            if (FindNode(folder) is DiskFolderNode listed)
                listed.Reset();
            OpenPath(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            AppMessageBox.Show(owner, $"Unable to create new archive.\n\n{e.Message}", "Create archive", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void CreateLegacyDiskArchive(LegacyArchiveSession session, string path, LegacyArchiveFormat format, bool overwrite = false)
    {
        string staging = Path.Combine(Path.GetDirectoryName(path)!, $".opensix-{Guid.NewGuid():N}{ArchiveExtension(format)}");
        try
        {
            session.Create(staging, format);
            if (overwrite && FindNode(path) is BrowserArchiveNode openArchive)
                openArchive.CloseDetachedArchives();
            File.Move(staging, path, overwrite);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
