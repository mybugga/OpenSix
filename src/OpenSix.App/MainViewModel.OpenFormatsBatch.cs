using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    record StagedOpenFormatsFile(OpenFormatsImportSource Source, string Path);

    public ICommand ImportOpenFormatsBatchCommand { get; private set; } = null!;

    void InitializeOpenFormatsBatch() =>
        ImportOpenFormatsBatchCommand = new RelayCommand(ImportOpenFormatsBatch, () => OpenFormatsGame(Current) != null);

    GameKind? OpenFormatsGame(BrowserNode? location)
    {
        if (!CanEditAt(location))
            return null;
        if (Game is { IsRdr2: true })
            return GameKind.Rdr2;
        if (Game?.IsGtaV != false || IsArchiveLocation(location))
            return Game?.Kind == GameKind.GtaVEnhanced ? GameKind.GtaVEnhanced : GameKind.GtaVLegacy;
        return Game is { UsesLegacyArchives: true } game ? game.Kind : null;
    }

    void ImportOpenFormatsBatch()
    {
        if (Current is not { } location || OpenFormatsGame(location) is not { } game ||
            Application.Current.MainWindow is not { } owner)
            return;
        if (OpenFormatsImportWindow.ChooseFiles(owner, game) is not { Count: > 0 } sources)
            return;

        var issues = new List<string>();
        int imported = 0;
        var window = new OpenFormatsImportWindow(owner, location.DisplayPath, game, sources, settings.ProtectMeshesOnImport,
            async (selected, options, progress) => imported = await RunOpenFormatsImport(location, selected, options, issues, progress));
        if (window.ShowDialog() != true)
            return;

        StatusMessage = imported == 1 ? "Imported 1 file." : $"Imported {imported:N0} files.";
        if (issues.Count > 0)
            OpenFormatsValidatorWindow.ShowImportErrors(owner, issues);
    }

    internal async Task<int> RunOpenFormatsImport(BrowserNode location, IReadOnlyList<OpenFormatsImportSource> sources,
        OpenFormatsImportOptions options, List<string> issues, IProgress<double> progress)
    {
        if (!ReferenceEquals(Current, location) || OpenFormatsGame(location) is not { } targetGame)
        {
            issues.Add("The selected destination is no longer available for editing.");
            return 0;
        }

        var imported = new List<string>();
        string? staging = null;
        try
        {
            bool inEnhanced = Game is { Executable: "GTA5_Enhanced.exe" } game &&
                IsAtOrBelow(location.DisplayPath, game.Folder);
            staging = Directory.CreateTempSubdirectory("OpenSix-openFormats-").FullName;
            IsBusy = true;
            try
            {
                string? oodleLibrary = Rdr2?.OodleLibrary;
                var staged = await Task.Run(() => StageOpenFormatsFiles(sources, staging, targetGame, inEnhanced, options, issues, progress,
                    oodleLibrary));
                if (staged.Count == 0)
                    return 0;
                if (!ReferenceEquals(Current, location) || !IsEditMode)
                {
                    issues.Add("The selected destination is no longer available for editing.");
                    return 0;
                }

                if (location is DiskFolderNode disk)
                {
                    EditDisk(disk, "Unable to save the converted files.", () =>
                    {
                        foreach (var file in staged)
                        {
                            try
                            {
                                SaveOpenFormatsDiskFile(file.Path, Path.Combine(disk.FullPath, file.Source.OutputName));
                                imported.Add(file.Source.OutputName);
                            }
                            catch (Exception e) when (IsOpenFormatsFileError(e))
                            {
                                issues.Add($"{file.Source.Path}\n{e.Message}");
                            }
                        }
                        return imported;
                    });
                    return imported.Count;
                }

                if (IsLegacyEditLocation(location))
                {
                    IsBusy = false;
                    bool savedLegacy = await EditLegacyArchive(LegacyAdditionTarget(location), "Unable to save the converted files.", edit =>
                    {
                        foreach (var file in staged)
                        {
                            try
                            {
                                imported.Add(edit.AddFile(file.Source.OutputName, file.Path));
                            }
                            catch (Exception e) when (IsOpenFormatsFileError(e))
                            {
                                issues.Add($"{file.Source.Path}\n{e.Message}");
                            }
                        }
                        return imported;
                    }, e => issues.Add($"{location.DisplayPath}\n{e.Message}"));
                    if (!savedLegacy && issues.Count == 0)
                        issues.Add("The archive destination could not be opened for editing.");
                    return savedLegacy ? imported.Count : 0;
                }

                bool saved = await EditArchive(location, "Unable to save the converted files.", edit =>
                {
                    var folder = FolderOf(edit);
                    var paths = new List<string>(staged.Count);
                    foreach (var file in staged)
                    {
                        if (folder.FindChild(file.Source.OutputName) is not Rpf7FolderItem)
                            paths.Add(file.Path);
                        else
                            issues.Add($"{file.Source.Path}\nThe destination already contains a folder named '{file.Source.OutputName}'.");
                    }
                    edit.Editor.AddFromDisk(folder, paths, imported.Add);
                    return imported;
                }, e => issues.Add($"{location.DisplayPath}\n{e.Message}"));
                if (!saved && issues.Count == 0)
                    issues.Add("The archive destination could not be opened for editing.");
                return saved ? imported.Count : 0;
            }
            finally
            {
                IsBusy = false;
            }
        }
        catch (Exception e) when (IsOpenFormatsFileError(e))
        {
            issues.Add(e.Message);
            return imported.Count;
        }
        finally
        {
            if (staging != null)
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(staging))
                        File.Delete(file);
                    Directory.Delete(staging);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    issues.Add($"OpenSix could not remove its temporary files in {staging}.\n{e.Message}");
                }
            }
        }
    }

    static IReadOnlyList<StagedOpenFormatsFile> StageOpenFormatsFiles(IReadOnlyList<OpenFormatsImportSource> sources,
        string staging, GameKind game, bool inEnhanced, OpenFormatsImportOptions options, List<string> issues, IProgress<double> progress,
        string? oodleLibrary)
    {
        var staged = new Dictionary<string, StagedOpenFormatsFile>(StringComparer.OrdinalIgnoreCase);
        string pending = Path.Combine(staging, "pending");
        for (int index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            try
            {
                if (OpenFormatsImportWindow.CreateSource(source.Path, game) is not { } expected ||
                    !source.OutputName.Equals(expected.OutputName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected game does not support this openFormats import.");
                string extension = Path.GetExtension(source.OutputName).ToLowerInvariant();
                if (inEnhanced && extension is ".ytd" or ".ydr" or ".ydd" or ".ybn" or ".ybd" or ".awc")
                    throw new InvalidDataException($"{Path.GetExtension(source.Path).ToUpperInvariant()} creates a Legacy resource. Choose a Legacy destination.");
                byte[] data = extension switch
                {
                    ".ytd" => OtdFile.Load(source.Path, TextureFileImages.Decode).Save(),
                    ".ydr" or ".ydd" => DrawableOpenFormats.Import(source.Path, options.ProtectMeshes, options.BundleRoot, TextureFileImages.Decode),
                    ".wdr" or ".wdd" when game == GameKind.MaxPayne3 => MaxPayneDrawableOpenFormats.Import(source.Path, TextureFileImages.Decode),
                    ".wdr" or ".wdd" => GtaIvDrawableOpenFormats.Import(source.Path, TextureFileImages.Decode),
                    ".wft" => WftOpenFormats.Import(source.Path, TextureFileImages.Decode),
                    ".wad" => WadOpenFormats.Import(source.Path),
                    ".awc" when game == GameKind.MaxPayne3 => AwcOpenFormats.ImportMaxPayne3(source.Path),
                    ".awc" => AwcOpenFormats.Import(source.Path),
                    ".ybn" or ".ybd" => CollisionOpenFormats.Import(source.Path),
                    ".yvr" => VehicleRecordingOpenFormats.Import(source.Path),
                    ".wbn" or ".wbd" => GtaIvCollisionOpenFormats.Import(source.Path),
                    ".gxt2" => Gxt2File.FromOxt(File.ReadAllText(source.Path)).Save(),
                    ".gxt" => ImportLegacyTextTable(source.Path),
                    ".yldb" => ImportRdr2LanguageTable(source.Path, oodleLibrary),
                    ".wpl" => PlacementFile.FromText(File.ReadAllText(source.Path), game == GameKind.MaxPayne3 ? 5 : 3),
                    ".wnv" => NavmeshOpenFormats.FromText(File.ReadAllText(source.Path)),
                    ".wtd" when game == GameKind.MaxPayne3 => MaxPayneWtdOpenFormats.Import(source.Path, TextureFileImages.Decode),
                    ".cut" when game == GameKind.MaxPayne3 => RbfFile.FromXml(File.ReadAllText(source.Path)),
                    ".wtd" => WtdOpenFormats.Import(source.Path, TextureFileImages.Decode),
                    _ => throw new InvalidDataException("Unsupported openFormats source."),
                };

                string output = staged.TryGetValue(source.OutputName, out var prior)
                    ? prior.Path : Path.Combine(staging, source.OutputName);
                File.WriteAllBytes(pending, data);
                File.Move(pending, output, overwrite: true);
                staged[source.OutputName] = new(source with { OutputName = Path.GetFileName(output) }, output);
            }
            catch (Exception e) when (IsOpenFormatsFileError(e))
            {
                issues.Add($"{source.Path}\n{e.Message}");
            }
            progress.Report((double)(index + 1) / sources.Count);
        }
        return staged.Values.ToArray();
    }

    static byte[] ImportLegacyTextTable(string path)
    {
        using var input = new StreamReader(path, new UTF8Encoding(false, throwOnInvalidBytes: true));
        try
        {
            return GxtFile.FromOxt(input).Save();
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("The OXT file contains invalid text.", error);
        }
    }

    static void SaveOpenFormatsDiskFile(string staged, string destination)
    {
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(staged, pending);
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    internal static bool IsOpenFormatsFileError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException or ArgumentException or OverflowException or
        NotSupportedException or FormatException;
}
