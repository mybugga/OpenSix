using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Tools;

namespace OpenSix.App;

/// <summary>
/// openFormats errors go to OpenIV's validator window. Validation runs the batch importer's own conversion into a
/// temporary folder and keeps nothing, so every format the importer supports, including ones added later, is checked the
/// same way it would be imported.
/// </summary>
public sealed partial class MainViewModel
{
    public ICommand ValidateOpenFormatsCommand { get; private set; } = null!;

    void InitializeOpenFormatsValidation() =>
        ValidateOpenFormatsCommand = new RelayCommand(ValidateOpenFormats, () => !IsBusy && OpenFormatsValidationGame != null);

    /// <summary>The game whose openFormats the validator checks; unlike import, it needs no editable destination.</summary>
    GameKind? OpenFormatsValidationGame => Game switch
    {
        { UsesLegacyArchives: true } game => game.Kind,
        { Kind: GameKind.GtaVEnhanced } => GameKind.GtaVEnhanced,
        { Kind: GameKind.GtaVLegacy or GameKind.GtaVConsole } => GameKind.GtaVLegacy,
        _ => null,
    };

    async void ValidateOpenFormats()
    {
        if (OpenFormatsValidationGame is not { } game || Application.Current.MainWindow is not { } owner ||
            OpenFormatsImportWindow.ChooseFiles(owner, game) is not { Count: > 0 } sources)
            return;

        var issues = new List<string>();
        string? staging = null;
        IsBusy = true;
        try
        {
            staging = Directory.CreateTempSubdirectory("OpenSix-openFormats-").FullName;
            string folder = staging;
            var options = new OpenFormatsImportOptions(settings.ProtectMeshesOnImport, null);
            string? oodleLibrary = Rdr2?.OodleLibrary;
            await Task.Run(() => StageOpenFormatsFiles(sources, folder, game, inEnhanced: false, options, issues, new Progress<double>(),
                oodleLibrary));
        }
        catch (Exception e) when (IsOpenFormatsFileError(e))
        {
            issues.Add(e.Message);
        }
        finally
        {
            IsBusy = false;
            if (staging != null)
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    issues.Add($"OpenSix could not remove its temporary files in {staging}.\n{e.Message}");
                }
            }
        }

        var passed = sources.Where(source => !issues.Any(issue => issue.StartsWith(source.Path + "\n", StringComparison.OrdinalIgnoreCase)))
            .Select(source => OpenFormatsValidatorWindow.Passed(source.Path)).ToArray();
        OpenFormatsValidatorWindow.ShowValidation(owner, issues, passed);
    }

    /// <summary>Runs one openFormats conversion in the background, adding its error to <paramref name="issues"/>.</summary>
    async Task<T?> WithOpenFormatsCheck<T>(string path, Func<T> work, List<string> issues) where T : class
    {
        IsBusy = true;
        try
        {
            return await Task.Run(work);
        }
        catch (Exception e) when (IsOpenFormatsFileError(e))
        {
            issues.Add($"{path}\n{e.Message}");
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Lists failed imports in OpenIV's validator window, as OpenIV's import report does.</summary>
    static void ReportOpenFormatsImportErrors(IReadOnlyList<string> issues)
    {
        if (issues.Count > 0 && Application.Current.MainWindow is { } owner)
            OpenFormatsValidatorWindow.ShowImportErrors(owner, issues);
    }
}
