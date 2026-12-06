using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Imaging;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static readonly UTF8Encoding OxtEncoding = new(encoderShouldEmitUTF8Identifier: true);

    public ICommand ExportOxtCommand { get; private set; } = null!;
    public ICommand ImportOxtCommand { get; private set; } = null!;
    public ICommand ValidateOxtCommand { get; private set; } = null!;
    public ICommand ExportYldbOxtCommand { get; private set; } = null!;
    public ICommand ExportOtdCommand { get; private set; } = null!;
    public ICommand ImportOtdCommand { get; private set; } = null!;
    public ICommand ValidateOtdCommand { get; private set; } = null!;
    public ICommand ExportDrawableOpenFormatsCommand { get; private set; } = null!;

    TextureImageFormat OpenFormatsImageFormat => Enum.IsDefined(settings.OpenFormatsTextureExportFormat)
        ? settings.OpenFormatsTextureExportFormat : TextureImageFormat.Dds;

    void InitializeOpenFormats()
    {
        ExportOxtCommand = new RelayCommand(parameter => ExportOxt(Selected(parameter)[0]),
            parameter => Selected(parameter) is [var node] && !node.IsContainer &&
                (UsesGtaVFormats(node) && node.Name.EndsWith(".gxt2", StringComparison.OrdinalIgnoreCase) ||
                 Game?.UsesLegacyArchives == true && node.Name.EndsWith(".gxt", StringComparison.OrdinalIgnoreCase)));
        ImportOxtCommand = new RelayCommand(ImportOxt, () => CanImportGtaVFormats ||
            OpenFormatsGame(Current) is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3 or GameKind.Rdr2);
        ValidateOxtCommand = new RelayCommand(ValidateOxt);
        ExportYldbOxtCommand = new RelayCommand(parameter => ExportRdr2LanguageTableOxt(Selected(parameter)[0]),
            parameter => Rdr2 != null && Selected(parameter) is [var node] && !node.IsContainer && IsRdr2LanguageTableName(node.Name));
        ExportOtdCommand = new RelayCommand(parameter => ExportOtd(Selected(parameter)[0]),
            parameter => Selected(parameter) is [var node] && !node.IsContainer && UsesGtaVFormats(node) &&
                node.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase));
        ImportOtdCommand = new RelayCommand(ImportOtd, () => CanImportGtaVFormats);
        ValidateOtdCommand = new RelayCommand(ValidateOtd);
        ExportDrawableOpenFormatsCommand = new RelayCommand(parameter => ExportDrawableOpenFormats(Selected(parameter)[0]),
            parameter => Selected(parameter) is [var node] && !node.IsContainer && UsesGtaVFormats(node) &&
                DrawableOpenFormats.DescriptorExtension(node.Name) != null);
    }

    void ExportOxt(BrowserNode node)
    {
        try
        {
            if (ReadBytes(node) is not { } bytes)
                return;
            var dialog = new SaveFileDialog
            {
                Title = "Export text table as OXT",
                FileName = Path.GetFileNameWithoutExtension(node.Name) + ".oxt",
                Filter = "openFormats text tables (*.oxt)|*.oxt",
            };
            if (dialog.ShowDialog() != true)
                return;
            if (node.Name.EndsWith(".gxt", StringComparison.OrdinalIgnoreCase))
            {
                var session = LegacySessionFor(node);
                WriteLegacyOxt(dialog.FileName, ReadLegacyTextTable(node.Name, bytes, session), session?.TextNames);
            }
            else
                WriteContentText(dialog.FileName, Gxt2File.Load(bytes).ToOxt(), OxtEncoding);
            StatusMessage = $"Exported {dialog.FileName}.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppMessageBox.Show(e.Message, "Export text table", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    async void ImportOxt()
    {
        if (Current is not { } location || OpenFormatsGame(location) is not { } game ||
            !(CanImportGtaVFormats || game is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3 or GameKind.Rdr2) ||
            ChooseOxt("Import OXT into the current folder") is not { } path)
            return;
        if (game is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3 or GameKind.Rdr2)
        {
            const string title = "Import text table";
            string expected = game == GameKind.Rdr2 ? ".yldb" : ".gxt";
            if (OpenFormatsImportWindow.CreateSource(path, game) is not { OutputName: var outputName } source ||
                !outputName.EndsWith(expected, StringComparison.OrdinalIgnoreCase))
            {
                AppMessageBox.Show(game == GameKind.Rdr2 ? $"Choose a {YldbFile.OpenFormatsVersion} OXT file." : "Choose a Version 4 OXT file.",
                    title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (location.Children.Any(child => child.Name.Equals(source.OutputName, StringComparison.OrdinalIgnoreCase)) &&
                AppMessageBox.Show($"Replace \"{source.OutputName}\" in the current folder?", title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var issues = new List<string>();
            int saved = await RunOpenFormatsImport(location, [source], new OpenFormatsImportOptions(false, null), issues, new Progress<double>());
            if (saved == 1)
                StatusMessage = $"Imported {source.OutputName}.";
            ReportOpenFormatsImportErrors(issues);
            return;
        }
        string name = Path.GetFileNameWithoutExtension(path) + ".gxt2";
        byte[] data;
        try
        {
            data = Gxt2File.FromOxt(File.ReadAllText(path)).Save();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            ReportOpenFormatsImportErrors([$"{path}\n{e.Message}"]);
            return;
        }

        await ImportOpenFormatsFile(location, name, data, "Import text table");
    }

    internal async Task ImportOpenFormatsFile(BrowserNode location, string name, byte[] data, string title)
    {
        if (!ReferenceEquals(location, Current) || !CanImportGtaVFormats)
            return;
        if (location.Children.Any(node => node.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
            AppMessageBox.Show($"Replace \"{name}\" in the current folder?", title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, $"Unable to import \"{name}\".", () =>
            {
                File.WriteAllBytes(Path.Combine(disk.FullPath, name), data);
                return [name];
            });
            return;
        }

        await EditArchive(location, $"Unable to import \"{name}\".", edit =>
        {
            var folder = FolderOf(edit);
            string relative = folder.Path.Length == 0 ? name : Path.Combine(folder.Path, name);
            edit.Editor.AddFile(relative, data);
            return [name];
        });
    }

    void ValidateOxt()
    {
        if (ChooseOxt("Validate OXT") is not { } path || Application.Current.MainWindow is not { } owner)
            return;
        try
        {
            string document = File.ReadAllText(path);
            int count = CountOxtEntries(document);
            OpenFormatsValidatorWindow.ShowValidation(owner, [], [OpenFormatsValidatorWindow.Passed(path, count)]);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            OpenFormatsValidatorWindow.ShowValidation(owner, [$"{path}\n{e.Message}"], []);
        }
    }

    static int CountOxtEntries(string document)
    {
        using var input = new StringReader(document);
        string? header;
        do
        {
            header = input.ReadLine()?.Trim();
        }
        while (header is "" || header?.StartsWith("//", StringComparison.Ordinal) == true);
        if (header?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [var keyword, "4"] &&
            keyword.Equals("Version", StringComparison.OrdinalIgnoreCase))
        {
            using var source = new StringReader(document);
            var iv = GxtFile.FromOxt(source);
            iv.Save();
            return iv.Tables.Sum(table => table.Entries.Count);
        }
        if (header?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [_, "5", "40"])
        {
            var language = YldbFile.FromOpenFormats(document);
            language.Save();
            return language.Entries.Count;
        }
        var table = Gxt2File.FromOxt(document);
        table.Save();
        return table.Entries.Count;
    }

    static string? ChooseOxt(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "openFormats text tables (*.oxt)|*.oxt" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    async void ExportOtd(BrowserNode node)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Legacy YTD as OTD",
            FileName = Path.GetFileNameWithoutExtension(node.Name) + ".otd",
            Filter = OtdFilter,
            OverwritePrompt = false,
        };
        if (dialog.ShowDialog() != true)
            return;
        string path = dialog.FileName;
        bool beside = settings.KeepOtdTexturesBesideDescriptor;
        TextureImageFormat format = OpenFormatsImageFormat;
        var result = await WithOpenFormatsProgress("Export texture dictionary", () =>
        {
            if (ReadBytes(node) is not { } bytes)
                return null;
            var dictionary = TextureDictionary.Load(bytes);
            OtdFile.Save(path, dictionary, texturesBesideDescriptor: beside, imageFormat: format, writeImage: TextureFileImages.Encode);
            return $"Exported {path}.";
        });
        if (result != null)
            StatusMessage = result;
    }

    async void ImportOtd()
    {
        if (!CanImportGtaVFormats || Current is not { } location)
            return;
        if (Game is { Executable: "GTA5_Enhanced.exe" } game && IsAtOrBelow(location.DisplayPath, game.Folder))
        {
            AppMessageBox.Show("OTD import creates a Legacy texture dictionary. Choose a Legacy archive or a folder outside the Enhanced installation.",
                "Import texture dictionary", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ChooseOtd("Import OTD into the current folder") is not { } path)
            return;
        var issues = new List<string>();
        if (await WithOpenFormatsCheck(path, () => OtdFile.Load(path, TextureFileImages.Decode).Save(), issues) is { } data)
            await ImportOpenFormatsFile(location, Path.GetFileNameWithoutExtension(path) + ".ytd", data,
                "Import texture dictionary");
        ReportOpenFormatsImportErrors(issues);
    }

    async void ValidateOtd()
    {
        if (ChooseOtd("Validate OTD and texture files") is not { } path || Application.Current.MainWindow is not { } owner)
            return;
        var issues = new List<string>();
        var dictionary = await WithOpenFormatsCheck(path, () => OtdFile.Load(path, TextureFileImages.Decode), issues);
        OpenFormatsValidatorWindow.ShowValidation(owner, issues,
            dictionary == null ? [] : [OpenFormatsValidatorWindow.Passed(path, dictionary.Textures.Count, textures: true)]);
    }

    const string OtdFilter = "openFormats texture dictionaries (*.otd)|*.otd";

    static string? ChooseOtd(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = OtdFilter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    async void ExportDrawableOpenFormats(BrowserNode node)
    {
        string extension = DrawableOpenFormats.DescriptorExtension(node.Name)!;
        var dialog = new SaveFileDialog
        {
            Title = "Export Legacy drawable",
            FileName = Path.GetFileNameWithoutExtension(node.Name) + extension,
            Filter = $"openFormats drawable (*{extension})|*{extension}",
            OverwritePrompt = false,
        };
        if (dialog.ShowDialog() != true)
            return;

        TextureImageFormat format = OpenFormatsImageFormat;
        var result = await WithOpenFormatsProgress("Export drawable", () =>
        {
            if (ReadBytes(node) is not { } bytes)
                return null;
            DrawableOpenFormats.Export(bytes, node.Name, dialog.FileName, format, TextureFileImages.Encode);
            return $"Exported {dialog.FileName}.";
        });
        if (result != null)
            StatusMessage = result;
    }

    async Task<T?> WithOpenFormatsProgress<T>(string title, Func<T?> work) where T : class
    {
        IsBusy = true;
        try
        {
            return await Task.Run(work);
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException)
        {
            AppMessageBox.Show(e.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
