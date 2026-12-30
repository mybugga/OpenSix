using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSix.App.Infrastructure;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Services;

public sealed class Favorite : ObservableObject
{
    string name = "";

    public string Name
    {
        get => name;
        set => Set(ref name, value);
    }

    public string Path { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Filter { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservableCollection<Favorite>? Children { get; set; }
    [JsonIgnore]
    public bool IsFolder => Children != null;
}

/// <summary>Where a change of a file in one of GTA VI's own archives is written.</summary>
public enum Gta6EditTarget
{
    Mods,
    /// <summary>The archive itself, as long as the file fits in the old one's place there. (1 was a copy in the "mods" folder.)</summary>
    GameFile = 2,
}

public enum AppAppearance
{
    Light,
    Dark,
}

public enum TextEditorColors
{
    Application,
    Paper,
    Slate,
    Ocean,
    Blue,
    Classic,
    Monokai,
    Purple,
    Twilight,
    VisualStudio,
}

public enum CameraKeyboardLayout
{
    Qwerty,
    Azerty,
}

public sealed record BrowserSession(string GameFolder, string Location, string Filter);

public sealed class ViewportSettings
{
    public double Width { get; set; }
    public double Height { get; set; }
    public double SidebarWidth { get; set; }
    public bool ShowGrid { get; set; } = true;
    public bool ShowControls { get; set; } = true;
    public bool ShowEdges { get; set; }
    public bool ShowVertices { get; set; }
    public string EdgeColor { get; set; } = "#000000";
}

/// <summary>User settings, stored as JSON under %LOCALAPPDATA%\OpenSix.</summary>
public sealed partial class AppSettings
{
    internal static string SettingsDirectory => OpenSix.Core.AppDataFolder.Path;
    string settingsPath = Path.Combine(SettingsDirectory, "settings.json");

    internal IReadOnlyList<GameInstallation> CoreInstallations { get; set; } = [];
    internal bool LoadedFromDisk { get; private set; }
    public string? LastGameFolder { get; set; }
    public GameKind? LastGameKind { get; set; }
    public Rpf7Platform? LastGamePlatform { get; set; }
    public List<string> ConsoleGameFolders { get; set; } = [];
    public List<GameFolderPreference> GameFolders { get; set; } = [];
    public string? DefaultGameFolder { get; set; }
    public GameKind? DefaultGameKind { get; set; }
    public Rpf7Platform? DefaultGamePlatform { get; set; }
    public bool ShowGameSelectOnStartup { get; set; } = true;
    public string InterfaceLanguage { get; set; } = "en";
    public List<string> RecentArchives { get; set; } = [];
    public Dictionary<string, List<RecentArchive>> RecentArchivesByGame { get; set; } = [];
    public ObservableCollection<Favorite> Favorites { get; set; } = [];
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool ImportedCoreFavorites { get; set; }
    [GamePreference] public bool ShowMenuBar { get; set; } = true;
    [GamePreference] public bool ShowDirectoryTree { get; set; } = true;
    [GamePreference] public bool ShowToolBar { get; set; } = true;
    [GamePreference] public bool ShowSearchAndAddressBar { get; set; } = true;
    [GamePreference] public bool ShowStatusBar { get; set; } = true;
    [GamePreference] public bool ShowLivePreview { get; set; }
    [GamePreference] public string ViewMode { get; set; } = "Details";
    [GamePreference] public double BrowserWidth { get; set; }
    [GamePreference] public double BrowserHeight { get; set; }
    [GamePreference] public double TreeSidebarWidth { get; set; } = 220;
    /// <summary>The file list sort column. Null keeps OpenIV's default, sorting by name.</summary>
    [GamePreference] public string? BrowserSortColumn { get; set; }
    [GamePreference] public bool BrowserSortDescending { get; set; }
    /// <summary>The file list group column. Null keeps OpenIV's default of grouping by type; "None" turns grouping off.</summary>
    [GamePreference] public string? BrowserGroupColumn { get; set; }
    [GamePreference] public bool BrowserGroupDescending { get; set; }

    /// <summary>Mode at startup: read only (switching to Edit mode asks first) or Edit.</summary>
    public bool StartInEditMode { get; set; }

    /// <summary>Times the "switch to Edit mode" hint was shown (it stops after 3; "don't show again" sets 5).</summary>
    [GamePreference] public int EditModeHelpCount { get; set; }

    /// <summary>
    /// Edited archives keep the game's NG table encryption, so the unmodified game reads them. Off: written with
    /// the plain "OPEN" table like OpenIV does, which the game reads only with a plugin (OpenSix.asi or OpenIV.asi).
    /// </summary>
    public bool KeepGameEncryption { get; set; } = true;

    public bool DisplayDeleteConfirmationDialog { get; set; } = true;
    public bool UseRecycleBinForRealFiles { get; set; } = true;
    public bool AlwaysOpenArchiveAfterRebuild { get; set; }
    public bool ConfirmExit { get; set; }
    public bool AlwaysOpenExtendedItemMenu { get; set; }
    public bool UseAlternateFolderDrop { get; set; }
    public bool ClearFilterOnArchiveOpen { get; set; }
    public bool CloseArchivesWhenLaunchingGame { get; set; }
    public bool MinimizeWhenLaunchingGame { get; set; }
    // Saved under another name than before updates existed, when every settings file was written with it off.
    [JsonPropertyName("CheckForUpdates")]
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public bool InstallUpdatesAutomatically { get; set; }
    /// <summary>The version the user said No to at startup, which is not offered again there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclinedUpdate { get; set; }
    [GamePreference] public bool RestoreLastSession { get; set; }
    [GamePreference] public BrowserSession? LastSession { get; set; }

    public TextureImageFormat DefaultTextureExportFormat { get; set; } = TextureImageFormat.Dds;
    public TextureImageFormat OpenFormatsTextureExportFormat { get; set; } = TextureImageFormat.Dds;
    public bool KeepOtdTexturesBesideDescriptor { get; set; }
    public bool ProtectMeshesOnImport { get; set; }

    /// <summary>The user's GTA V Script Decompiler: its .exe or folder. Empty looks for a copy in the usual places.</summary>
    public string? ScriptDecompilerPath { get; set; }

    /// <summary>The Blender the GTA VI model porter runs (blender.exe). Empty looks for one in the usual places.</summary>
    public string? BlenderPath { get; set; }

    /// <summary>The folder of larp.exe, which runs GTA VI on PC and loads OpenSix's mods plugin from there.</summary>
    public string? Gta6RunnerFolder { get; set; }

    public Gta6EditTarget Gta6EditTarget { get; set; }

    /// <summary>The GTA VI "mods" folders whose Legacy copies, or the old ones after a conversion, the banner isn't to speak of.</summary>
    public List<string> Gta6LegacyNotNow { get; set; } = [];

    /// <summary>Save content writes GTA V .ysc scripts as the code GTA V Script Decompiler produces.</summary>
    public bool SaveScriptsAsDecompiledCode { get; set; }

    /// <summary>The GTA V Script Decompiler executable to run: the configured one, or one found when none is configured.</summary>
    internal string? FindScriptDecompiler() => string.IsNullOrWhiteSpace(ScriptDecompilerPath)
        ? ScriptDecompiler.Detect() : ScriptDecompiler.Resolve(ScriptDecompilerPath);
    [GamePreference] public double TextureEditorWidth { get; set; }
    [GamePreference] public double TextureEditorHeight { get; set; }
    [GamePreference] public double EmbeddedTextureEditorWidth { get; set; }
    [GamePreference] public double EmbeddedTextureEditorHeight { get; set; }
    [GamePreference] public bool TextureEditorOriginalSize { get; set; } = true;
    [GamePreference] public bool TextureEditorAlphaBackground { get; set; }
    [GamePreference] public double TextureEditorSidebarWidth { get; set; } = 250;
    [GamePreference] public bool TextureEditorGenerateMipmaps { get; set; } = true;
    [GamePreference] public bool TextureEditorThumbnailView { get; set; }
    [GamePreference] public int TextureEditorThumbnailSize { get; set; } = 2;
    /// <summary>The window colors; dark unless the user chose light.</summary>
    public AppAppearance Appearance { get; set; } = AppAppearance.Dark;
    public bool UseCustomModelBackground { get; set; }
    public string ModelBackgroundColor { get; set; } = "#FFFFFF";
    public bool ModelAntialiasing { get; set; } = true;
    public CameraKeyboardLayout ModelCameraLayout { get; set; } = CameraKeyboardLayout.Qwerty;
    [GamePreference] public bool DrawableViewerFreeCamera { get; set; }
    [GamePreference] public bool FragmentViewerFreeCamera { get; set; }
    [GamePreference] public bool CollisionViewerFreeCamera { get; set; } = true;
    [GamePreference] public bool NavmeshViewerFreeCamera { get; set; } = true;
    [GamePreference] public bool DrawableMultipleRendering { get; set; }
    [GamePreference] public bool WadAnimationRepeat { get; set; } = true;
    [GamePreference] public bool FragmentHideDescendants { get; set; }
    [GamePreference] public ViewportSettings DrawableViewport { get; set; } = new();
    [GamePreference] public ViewportSettings FragmentViewport { get; set; } = new() { ShowControls = false };
    [GamePreference] public ViewportSettings CollisionViewport { get; set; } = new();
    [GamePreference] public ViewportSettings NavmeshViewport { get; set; } = new();
    [GamePreference] public bool ShowCollisionNormals { get; set; }
    [GamePreference] public bool ShowNavmeshBounds { get; set; } = true;
    [GamePreference] public bool ShowNavmeshPortals { get; set; } = true;
    [GamePreference] public bool ShowNavmeshGeometry { get; set; } = true;
    [GamePreference] public bool TextViewerWordWrap { get; set; }
    [GamePreference] public bool TextViewerShowWhitespace { get; set; }
    [GamePreference] public double TextViewerWidth { get; set; }
    [GamePreference] public double TextViewerHeight { get; set; }
    [GamePreference] public double ScoViewerWidth { get; set; }
    [GamePreference] public double ScoViewerHeight { get; set; }
    public TextEditorColors TextEditorColors { get; set; }
    [GamePreference] public bool TextSearchAsYouType { get; set; } = true;
    [GamePreference] public bool TextSearchMatchCase { get; set; }
    [GamePreference] public bool TextSearchWholeWords { get; set; }
    [GamePreference] public bool TextSearchWrap { get; set; } = true;
    [GamePreference] public bool TextSearchHighlightResults { get; set; } = true;
    [GamePreference] public TextSearchMode TextSearchMode { get; set; }
    [GamePreference] public bool TextSearchInSelection { get; set; }
    public AwcPlaybackMode AudioPlaybackMode { get; set; } = AwcPlaybackMode.Stereo;
    [GamePreference] public bool AudioPlayWhenOpen { get; set; } = true;
    [GamePreference] public bool AudioAutoPlayNext { get; set; }
    public int AudioVolume { get; set; } = 100;
    public bool AudioMuted { get; set; }
    [GamePreference] public bool AudioSortByName { get; set; } = true;
    [GamePreference] public bool AudioSortAscending { get; set; } = true;
    [GamePreference] public bool AudioShowTrackHash { get; set; }
    [GamePreference] public int HashGeneratorAlgorithm { get; set; }
    [GamePreference] public int HashGeneratorOutputFormat { get; set; }
    [GamePreference] public bool HashGeneratorAutoGenerate { get; set; } = true;
    [GamePreference] public double HashGeneratorWidth { get; set; }
    [GamePreference] public double HashGeneratorHeight { get; set; }

    /// <summary>The Package Installer asks for confirmation before installing.</summary>
    [GamePreference] public bool PackageInstallerShowConfirmDialog { get; set; } = true;

    // "mods" folder (GTA V)
    [GamePreference] public bool EditingOutOfModsFolderNotification { get; set; } = true;
    [GamePreference] public bool AllowEditModeOnlyInModsFolder { get; set; }
    [GamePreference] public string UpdateRpfTimeKey { get; set; } = "";
    [GamePreference] public bool UpdateRpfOutdated { get; set; }

    public static AppSettings Load() => LoadFrom(Path.Combine(SettingsDirectory, "settings.json"), new AppSettings());

    internal static AppSettings LoadFrom(string path, AppSettings defaults, bool trackLegacyGamePreferences = false)
    {
        for (int attempt = 1; File.Exists(path); attempt++)
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.Deserialize<AppSettings>() is { } saved)
                {
                    saved.settingsPath = path;
                    saved.LoadedFromDisk = true;
                    if (trackLegacyGamePreferences && !saved.UsesCoreGamePreferences)
                        saved.legacyGamePreferenceNames = document.RootElement.EnumerateObject().Select(property => property.Name)
                            .ToHashSet(StringComparer.Ordinal);
                    return saved;
                }
                break;
            }
            // Another OpenSix may be replacing the file at this moment; it is readable again a moment later.
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(50 * attempt);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                break;
            }
        }
        // Starting with defaults saves them over the file on exit, so a file that couldn't be read is kept beside it.
        KeepUnreadable(path);
        defaults.settingsPath = path;
        return defaults;
    }

    static void KeepUnreadable(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, Path.ChangeExtension(path, $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Save()
    {
        try
        {
            SaveCoreGamePreferences();
            WriteSettingsFile(settingsPath, this);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void WriteSettingsFile<T>(string path, T data)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string staged = Path.Combine(directory, $".opensix-settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = File.Open(staged, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(output, data, new JsonSerializerOptions { WriteIndented = true });
            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
