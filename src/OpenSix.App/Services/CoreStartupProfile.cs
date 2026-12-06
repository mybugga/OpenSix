using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Services;

internal sealed partial class CoreStartupProfile
{
    readonly string settingsPath;
    readonly string sourceDirectory;
    readonly XElement root;

    CoreStartupProfile(string path, XElement root)
    {
        this.root = root;
        sourceDirectory = Path.GetDirectoryName(path)!;
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        settingsPath = Path.Combine(AppSettings.SettingsDirectory, "Profiles", id + ".json");
    }

    internal static CoreStartupProfile Open(string path)
    {
        path = Path.GetFullPath(path);
        using var input = File.OpenRead(path);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "ApplicationConfig")
            throw new InvalidDataException("The core file must contain an ApplicationConfig element.");
        return new CoreStartupProfile(path, root);
    }

    internal IReadOnlyList<GameInstallation> Installations()
    {
        var installs = new List<GameInstallation>();
        foreach (var (game, platform) in ConfiguredGames())
        {
            var kind = ReadGame(game.Attribute("id")?.Value, platform);
            string? folder = game.Element("game")?.Element("path")?.Value.Trim();
            if (kind != GameKind.Unknown && folder != null &&
                GameInstallations.TryCreate(folder, kind, platform) is { } install)
                installs.Add(install);
        }
        return installs;
    }

    IEnumerable<(XElement Game, Rpf7Platform Platform)> ConfiguredGames()
    {
        foreach (var section in root.Element("games")?.Elements("platform") ?? [])
            if (ConsoleGameFolder.PlatformFromId(section.Attribute("id")?.Value) is { } platform)
                foreach (var game in section.Elements("game"))
                    yield return (game, platform);
    }

    static GameKind ReadGame(string? id, Rpf7Platform? platform) => platform switch
    {
        Rpf7Platform.Pc => GameInstallations.GetGameId(id),
        not null when GameInstallations.GetGameId(id) == GameKind.GtaVLegacy => GameKind.GtaVConsole,
        _ => GameKind.Unknown,
    };

    internal Rpf7Platform? DefaultPlatform => ConsoleGameFolder.PlatformFromId(
        root.Element("global")?.Element("GameDefaultPlatformId")?.Value.Trim() ?? "pc");

    internal GameKind DefaultGame =>
        ReadGame(root.Element("global")?.Element("GameDefaultId")?.Value.Trim() ?? "Five", DefaultPlatform);

    internal AppSettings LoadSettings(IReadOnlyList<GameInstallation> installs)
    {
        var global = root.Element("global");
        var formats = root.Element("formats");
        string? Value(string name) => global?.Element(name)?.Value.Trim();
        bool Boolean(string name, bool defaultValue = false) => ReadBoolean(global, name, defaultValue);

        var defaults = new AppSettings
        {
            DefaultGameFolder = installs.FirstOrDefault(install => install.Kind == DefaultGame && install.ArchivePlatform == DefaultPlatform)?.Folder,
            DefaultGameKind = DefaultGame,
            DefaultGamePlatform = DefaultPlatform,
            InterfaceLanguage = InterfaceLocalization.AvailableLanguage(Value("lang")),
            ShowGameSelectOnStartup = Boolean("ShowSelectGameScreen", true),
            StartInEditMode = Value("WorkMode") == "0",
            DefaultTextureExportFormat = TextureFormat(Value("ToolsDefTextureExportFormat")),
            OpenFormatsTextureExportFormat = TextureFormat(formats?.Element("DefTextureExportFormat")?.Value.Trim()),
            KeepOtdTexturesBesideDescriptor = ReadBoolean(formats, "NotExportTextureToFolder"),
            ProtectMeshesOnImport = ReadBoolean(formats, "ProtectModels"),
            AlwaysOpenArchiveAfterRebuild = Boolean("AlwaysOpenArchiveAfterRebuild"),
            MinimizeWhenLaunchingGame = Boolean("MinimizeAtStartGame"),
            UseRecycleBinForRealFiles = Boolean("UseRecycleBinInContentArchives", true),
            DisplayDeleteConfirmationDialog = Boolean("DisplayDeleteConfirmationDialog", true),
            CloseArchivesWhenLaunchingGame = Boolean("CloseArchivesAtStartGame"),
            InstallUpdatesAutomatically = Boolean("InstallUpdatesAutomatically"),
            ClearFilterOnArchiveOpen = Boolean("ClearFilterOpenArchive"),
            UseAlternateFolderDrop = Boolean("UseAlternativeWayOfAddingFolders"),
            ConfirmExit = Boolean("ConfirmAppClose"),
            AlwaysOpenExtendedItemMenu = Boolean("AlwaysOnExtendedContextMenu"),
            Appearance = Value("AppColorThemeIndex") == "0" ? AppAppearance.Light : AppAppearance.Dark,
            TextEditorColors = Value("TextEditorColorsJson")?.ToUpperInvariant() switch
            {
                "BLUE" => TextEditorColors.Blue,
                "CLASSIC" => TextEditorColors.Classic,
                "MONOKAI" => TextEditorColors.Monokai,
                "OCEAN" => TextEditorColors.Ocean,
                "PURPLE" => TextEditorColors.Purple,
                "TWILIGHT" => TextEditorColors.Twilight,
                "VISUAL STUDIO [TM]" => TextEditorColors.VisualStudio,
                _ => TextEditorColors.Application,
            },
            ModelCameraLayout = Value("RenderCameraControl") == "1" ? CameraKeyboardLayout.Azerty : CameraKeyboardLayout.Qwerty,
            ModelAntialiasing = Boolean("RenderAntialiasing", true),
            AudioPlaybackMode = Value("MultichannelAudioPlayback") switch
            {
                "0" => AwcPlaybackMode.Mono,
                "2" => AwcPlaybackMode.Multichannel,
                _ => AwcPlaybackMode.Stereo,
            },
        };
        if (Value("RenderBackgroundColor") == "1" && ReadColor(Value("RenderBackgroundColorValue")) is byte[] color)
        {
            defaults.UseCustomModelBackground = true;
            defaults.ModelBackgroundColor = "#" + Convert.ToHexString(color);
        }
        var settings = AppSettings.LoadFrom(settingsPath, defaults, trackLegacyGamePreferences: true);
        if (settings.DefaultGameKind == null && defaults.DefaultGameFolder != null &&
            defaults.DefaultGameFolder.Equals(settings.DefaultGameFolder, StringComparison.OrdinalIgnoreCase))
        {
            settings.DefaultGameKind = defaults.DefaultGameKind;
            settings.DefaultGamePlatform = defaults.DefaultGamePlatform;
        }
        settings.CoreProfile = this;
        ImportFavorites(settings);
        return settings;
    }

    static BrowserSession? ReadLastSession(XElement? session, string folder)
    {
        string? archive = session?.Element("ArchivePath")?.Value.Trim();
        if (string.IsNullOrEmpty(archive))
            return null;
        string? entry = session?.Element("ItemPath")?.Value.Trim().TrimStart('\\', '/');
        string filter = session?.Element("SearchFilter")?.Value.Trim() ?? "";
        try
        {
            return new BrowserSession(folder, Path.GetFullPath(Path.Combine(archive, entry ?? ""), folder), filter);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    static bool ReadBoolean(XElement? section, string name, bool fallback = false) =>
        bool.TryParse(section?.Element(name)?.Value, out bool value) ? value : fallback;

    static TextureImageFormat TextureFormat(string? value) => value switch
    {
        "0" => TextureImageFormat.Png,
        "2" => TextureImageFormat.Bmp,
        "3" => TextureImageFormat.Jpeg,
        _ => TextureImageFormat.Dds,
    };

    static byte[]? ReadColor(string? text)
    {
        if (text == null)
            return null;
        uint value;
        if (text.StartsWith('$'))
        {
            if (!uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
                return null;
        }
        else if (!uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return null;

        // The Windows color picker stores red in the least-significant byte.
        return [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];
    }
}
