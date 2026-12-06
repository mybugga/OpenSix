using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Tools;

internal sealed record OpenFormatsImportSource(string Path, string OutputName)
{
    public bool SupportsMeshOptions => System.IO.Path.GetExtension(OutputName).ToLowerInvariant() is ".ydr" or ".ydd";
}

internal sealed record OpenFormatsImportOptions(bool ProtectMeshes, string? BundleRoot);

public partial class OpenFormatsImportWindow : Window
{
    readonly ObservableCollection<OpenFormatsImportSource> sources;
    readonly Func<IReadOnlyList<OpenFormatsImportSource>, OpenFormatsImportOptions, IProgress<double>, Task> import;
    readonly GameKind game;
    bool importing;
    string? bundleRoot;

    internal OpenFormatsImportWindow(Window owner, string destination, GameKind game, IReadOnlyList<OpenFormatsImportSource> paths,
        bool protectMeshesByDefault, Func<IReadOnlyList<OpenFormatsImportSource>, OpenFormatsImportOptions, IProgress<double>, Task> import)
    {
        this.game = game;
        this.import = import;
        sources = new ObservableCollection<OpenFormatsImportSource>(paths);
        InitializeComponent();
        Owner = owner;
        Destination.Text = destination;
        Destination.ToolTip = destination;
        Sources.ItemsSource = sources;
        ProtectMeshes.IsChecked = protectMeshesByDefault;
        RefreshOptions();
    }

    internal static IReadOnlyList<OpenFormatsImportSource> ChooseFiles(Window owner, GameKind game)
    {
        string patterns = game switch
        {
            GameKind.GtaIv or GameKind.Eflc => "*.opl;*.otd;*.oxt;*.onv;*.odr;*.odd;*.oft;*.oad;*.obn;*.obd",
            GameKind.MaxPayne3 => "*.opl;*.otd;*.oxt;*.odr;*.odd;*.oac;*.cut.xml",
            GameKind.GtaVLegacy => "*.oxt;*.otd;*.odr;*.odd;*.obn;*.obd;*.ovr;*.oac",
            GameKind.Rdr2 => "*.oxt",
            _ => "*.oxt;*.otd;*.odr;*.odd;*.obn;*.obd;*.ovr",
        };
        var picker = new OpenFileDialog
        {
            Title = "Choose openFormats source files",
            Filter = $"Supported openFormats files ({patterns})|{patterns}|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (picker.ShowDialog(owner) != true)
            return [];

        var accepted = new List<OpenFormatsImportSource>();
        var unsupported = new List<string>();
        foreach (string path in picker.FileNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (CreateSource(path, game) is not { } source)
                unsupported.Add(Path.GetFileName(path));
            else
                accepted.Add(source);
        }
        if (unsupported.Count > 0)
            AppMessageBox.Show(owner, $"These file types cannot be imported.\n\n{string.Join("\n", unsupported)}",
                "Import openFormats", MessageBoxButton.OK, MessageBoxImage.Warning);
        return accepted;
    }

    internal static OpenFormatsImportSource? CreateSource(string path, GameKind game)
    {
        if (game == GameKind.MaxPayne3 && path.EndsWith(".cut.xml", StringComparison.OrdinalIgnoreCase))
            return new OpenFormatsImportSource(path, Path.GetFileNameWithoutExtension(path));
        string sourceExtension = Path.GetExtension(path).ToLowerInvariant();
        string? extension = (game, sourceExtension) switch
        {
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, ".opl") => ".wpl",
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, ".otd") => ".wtd",
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, ".oxt") => ".gxt",
            (GameKind.GtaIv or GameKind.Eflc, ".onv") => ".wnv",
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, ".odr") => ".wdr",
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, ".odd") => ".wdd",
            (GameKind.GtaIv or GameKind.Eflc, ".oft") => ".wft",
            (GameKind.GtaIv or GameKind.Eflc, ".oad") => ".wad",
            (GameKind.GtaIv or GameKind.Eflc, ".obn") => ".wbn",
            (GameKind.GtaIv or GameKind.Eflc, ".obd") => ".wbd",
            (GameKind.MaxPayne3, ".oac") => ".awc",
            (GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3, _) => null,
            (GameKind.Rdr2, ".oxt") => ".yldb",
            (GameKind.Rdr2, _) => null,
            (GameKind.GtaVLegacy, ".oac") => ".awc",
            (_, ".oxt") => ".gxt2",
            (_, ".otd") => ".ytd",
            (_, ".ovr") => ".yvr",
            _ => DrawableOpenFormats.ResourceExtension(path) ?? CollisionOpenFormats.ResourceExtension(path),
        };
        return extension != null ? new OpenFormatsImportSource(path, Path.ChangeExtension(Path.GetFileName(path), extension)) : null;
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var existing = sources.Select(source => source.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var source in ChooseFiles(this, game))
            if (existing.Add(source.Path))
                sources.Add(source);
        RefreshOptions();
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var source in Sources.SelectedItems.Cast<OpenFormatsImportSource>().ToArray())
            sources.Remove(source);
        RefreshOptions();
    }

    void RefreshOptions()
    {
        ImportButton.IsEnabled = sources.Count > 0;
        MeshOptions.Visibility = sources.Any(source => source.SupportsMeshOptions) ? Visibility.Visible : Visibility.Collapsed;
        ClearBundleFolder.Visibility = bundleRoot == null ? Visibility.Collapsed : Visibility.Visible;
        BundleFolderPath.Text = bundleRoot ?? "";
        BundleFolderPath.ToolTip = bundleRoot;
    }

    void BundleFolder_Click(object sender, RoutedEventArgs e)
    {
        var chooser = new OpenFolderDialog
        {
            Title = "Choose the folder containing the drawable bundles",
            InitialDirectory = bundleRoot ?? Path.GetDirectoryName(sources.First(source => source.SupportsMeshOptions).Path),
        };
        if (chooser.ShowDialog(this) != true)
            return;
        bundleRoot = chooser.FolderName;
        RefreshOptions();
    }

    void ClearBundleFolder_Click(object sender, RoutedEventArgs e)
    {
        bundleRoot = null;
        RefreshOptions();
    }

    void Sources_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveButton.IsEnabled = !importing && Sources.SelectedItems.Count > 0;

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        importing = true;
        AddButton.IsEnabled = RemoveButton.IsEnabled = ImportButton.IsEnabled = CancelButton.IsEnabled = MeshOptions.IsEnabled = false;
        BatchProgress.Visibility = Visibility.Visible;
        try
        {
            await import(sources.ToArray(), new OpenFormatsImportOptions(ProtectMeshes.IsChecked == true, bundleRoot),
                new Progress<double>(fraction => BatchProgress.Value = fraction));
        }
        finally
        {
            importing = false;
        }
        DialogResult = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (importing)
            e.Cancel = true;
    }
}
