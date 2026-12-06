using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using OpenSix.Core.Archives.Rpf7;
using Microsoft.Win32;

namespace OpenSix.App.Services;

public enum GameKind
{
    Unknown,
    GtaVLegacy,
    GtaVEnhanced,
    Rdr2,
    GtaIv,
    Eflc,
    MaxPayne3,
    GtaVConsole,
    GtaVi,
}

public sealed record GameInstallation(string Title, string Platform, string Folder, string Executable)
{
    public string ExecutablePath => Path.Combine(Folder, Executable);
    public Rpf7Platform ArchivePlatform { get; init; } = Rpf7Platform.Pc;
    internal string? ConsoleArchive { get; init; }
    /// <summary>The file that identifies an Xbox Series folder, read to check access when the game is chosen.</summary>
    internal string? GameConfig { get; init; }
    internal string SetupFile => ConsoleArchive ?? GameConfig ?? ExecutablePath;
    public bool IsConsole => ArchivePlatform != Rpf7Platform.Pc;
    public GameKind Kind => IsConsole ? GameKind.GtaVConsole : GameInstallations.GetKind(Executable);
    public bool IsGtaV => Kind is GameKind.GtaVLegacy or GameKind.GtaVEnhanced;
    public bool IsRdr2 => Kind == GameKind.Rdr2;
    public bool UsesLegacyArchives => Kind is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3;
    public override string ToString() => $"{Title} - {Platform}";
}

/// <summary>Finds supported Windows game installations from the uninstall registry and launcher folders.</summary>
public static class GameInstallations
{
    internal sealed record SetupOption(string Title, string PlatformName, GameKind Kind, Rpf7Platform Platform);

    static readonly (string Executable, string Title, GameKind Kind, int SteamAppId)[] Editions =
    [
        ("GTA5.exe", "Grand Theft Auto V Legacy", GameKind.GtaVLegacy, 271590),
        ("GTA5_Enhanced.exe", "Grand Theft Auto V Enhanced", GameKind.GtaVEnhanced, 3240220),
        ("RDR2.exe", "Red Dead Redemption 2", GameKind.Rdr2, 1174180),
        ("GTAIV.exe", "Grand Theft Auto IV", GameKind.GtaIv, 12210),
        ("EFLC.exe", "Grand Theft Auto: Episodes from Liberty City", GameKind.Eflc, 12220),
        ("MaxPayne3.exe", "Max Payne 3", GameKind.MaxPayne3, 204100),
    ];

    static readonly string[] legacyFolderNames =
        ["Grand Theft Auto IV", "Grand Theft Auto IV Complete Edition", "Grand Theft Auto Episodes from Liberty City",
         "Grand Theft Auto IV Episodes from Liberty City", "Max Payne 3"];

    internal static GameKind GetKind(string executable) =>
        executable.Equals(XboxSeriesGameFolder.Executable, StringComparison.OrdinalIgnoreCase) ? GameKind.GtaVi :
        Editions.FirstOrDefault(edition => edition.Executable.Equals(executable, StringComparison.OrdinalIgnoreCase)).Kind;

    internal static GameKind GetGameId(string? id) => id?.ToUpperInvariant() switch
    {
        "IV" => GameKind.GtaIv,
        "EFLC" => GameKind.Eflc,
        "PAYNE" => GameKind.MaxPayne3,
        "FIVE" => GameKind.GtaVLegacy,
        "FIVEENHANCED" => GameKind.GtaVEnhanced,
        "RDR3" or "RDR2" => GameKind.Rdr2,
        "SIX" => GameKind.GtaVi,
        _ => GameKind.Unknown,
    };

    internal static string PackageGameId(GameKind kind) => kind switch
    {
        GameKind.GtaIv => "IV",
        GameKind.Eflc => "EFLC",
        GameKind.MaxPayne3 => "Payne",
        GameKind.GtaVLegacy or GameKind.GtaVEnhanced => "Five",
        _ => "",
    };

    /// <summary>OpenIV's short game name, used in the window title, the tree root and "Run" commands.</summary>
    internal static string ShortTitle(GameKind kind) => kind switch
    {
        GameKind.GtaVLegacy or GameKind.GtaVConsole => "GTA V",
        GameKind.GtaVEnhanced => "GTA V Enhanced",
        GameKind.GtaIv => "GTA IV",
        GameKind.Eflc => "EFLC",
        GameKind.MaxPayne3 => "Max Payne 3",
        GameKind.Rdr2 => "RDR 2",
        GameKind.GtaVi => "GTA VI",
        _ => "",
    };

    /// <summary>OpenIV's full game name in the status bar. GTA V Legacy is the game OpenIV calls Grand Theft Auto V.</summary>
    internal static string FullTitle(GameKind kind) => kind switch
    {
        GameKind.GtaVLegacy or GameKind.GtaVConsole => "Grand Theft Auto V",
        GameKind.GtaVEnhanced => "Grand Theft Auto V Enhanced",
        GameKind.GtaIv => "Grand Theft Auto IV",
        GameKind.Eflc => "Episodes from Liberty City",
        GameKind.MaxPayne3 => "Max Payne 3",
        GameKind.Rdr2 => "Red Dead Redemption 2",
        GameKind.GtaVi => XboxSeriesGameFolder.Title,
        _ => "",
    };

    /// <summary>
    /// The game's folder under Documents\Rockstar Games, shown below the game folder as "User documents - GTA V" in OpenIV.
    /// GTA V Enhanced keeps its own "GTAV Enhanced" folder.
    /// </summary>
    internal static string? UserDocumentsFolder(GameKind kind)
    {
        string? name = kind switch
        {
            GameKind.GtaVLegacy => "GTA V",
            GameKind.GtaVEnhanced => "GTAV Enhanced",
            GameKind.GtaIv or GameKind.Eflc => "GTA IV",
            GameKind.MaxPayne3 => "Max Payne 3",
            GameKind.Rdr2 => "Red Dead Redemption 2",
            _ => null,
        };
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return name == null || documents.Length == 0 ? null : Path.Combine(documents, "Rockstar Games", name);
    }

    internal static int GetSteamAppId(GameKind game) => Editions.FirstOrDefault(edition => edition.Kind == game).SteamAppId;

    internal static IEnumerable<SetupOption> SetupOptions()
    {
        foreach (var (_, title, kind, _) in Editions)
            yield return new SetupOption(title, "Windows", kind, Rpf7Platform.Pc);
        foreach (var platform in new[] { Rpf7Platform.PlayStation3, Rpf7Platform.Xbox360, Rpf7Platform.PlayStation4 })
            yield return new SetupOption("Grand Theft Auto V", ConsoleGameFolder.Label(platform), GameKind.GtaVConsole, platform);
        yield return new SetupOption(XboxSeriesGameFolder.Title, XboxSeriesGameFolder.Platform, GameKind.GtaVi, Rpf7Platform.Pc);
    }

    internal static GameInstallation? Find(IEnumerable<GameInstallation> installs, string? folder,
        GameKind? kind = null, Rpf7Platform? platform = null) =>
        installs.FirstOrDefault(install => string.Equals(install.Folder, folder, StringComparison.OrdinalIgnoreCase) &&
            (kind is null or GameKind.Unknown || install.Kind == kind) && (platform == null || install.ArchivePlatform == platform));

    public static List<GameInstallation> Detect(AppSettings settings)
    {
        var folders = new HashSet<string>(settings.CoreInstallations.Select(installation => installation.Folder),
            StringComparer.OrdinalIgnoreCase);
        folders.UnionWith((settings.ConsoleGameFolders ?? []).Where(folder => !string.IsNullOrWhiteSpace(folder)));
        if (!string.IsNullOrWhiteSpace(settings.LastGameFolder))
            folders.Add(settings.LastGameFolder);
        if (!string.IsNullOrWhiteSpace(settings.DefaultGameFolder))
            folders.Add(settings.DefaultGameFolder);
        using (var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
        {
            if (steam?.GetValue("SteamPath") is string steamRoot)
                folders.UnionWith(FindSteamInstallFolders(steamRoot));
        }
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var path in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var key = root.OpenSubKey(path);
                if (key == null)
                    continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    using var app = key.OpenSubKey(name);
                    if (app?.GetValue("DisplayName") is string display &&
                        (display.Contains("Grand Theft Auto V", StringComparison.OrdinalIgnoreCase) ||
                         display.Contains("Grand Theft Auto IV", StringComparison.OrdinalIgnoreCase) ||
                         display.Contains("Episodes from Liberty City", StringComparison.OrdinalIgnoreCase) ||
                         display.Contains("Max Payne 3", StringComparison.OrdinalIgnoreCase) ||
                         display.Contains("Red Dead Redemption 2", StringComparison.OrdinalIgnoreCase) ||
                         display.Equals("Red Dead Online", StringComparison.OrdinalIgnoreCase))
                        && app.GetValue("InstallLocation") is string location && location.Length > 0)
                        folders.Add(location.TrimEnd('\\', '"').TrimStart('"'));
                }
            }
        }
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            foreach (var candidate in new[]
            {
                @"Program Files\Rockstar Games\Grand Theft Auto V",
                @"Program Files\Rockstar Games\Grand Theft Auto V Enhanced",
                @"Program Files\Epic Games\GTAV",
                @"Epic Games\Grand Theft Auto V Legacy",
                @"Epic Games\Grand Theft Auto V Enhanced",
                @"Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
                @"Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V Enhanced",
                @"SteamLibrary\steamapps\common\Grand Theft Auto V",
                @"SteamLibrary\steamapps\common\Grand Theft Auto V Enhanced",
                @"Program Files\Rockstar Games\Red Dead Redemption 2",
                @"Program Files\Epic Games\RedDeadRedemption2",
                @"Epic Games\RedDeadRedemption2",
                @"Epic Games\Red Dead Redemption 2",
                @"Program Files (x86)\Steam\steamapps\common\Red Dead Redemption 2",
                @"SteamLibrary\steamapps\common\Red Dead Redemption 2",
            })
            {
                var folder = Path.Combine(drive.RootDirectory.FullName, candidate);
                if (Directory.Exists(folder))
                    folders.Add(folder);
            }
            foreach (string launcher in new[]
            {
                @"Program Files\Rockstar Games", @"Program Files (x86)\Rockstar Games",
                @"Program Files (x86)\Steam\steamapps\common", @"SteamLibrary\steamapps\common",
            })
            {
                foreach (string name in legacyFolderNames)
                {
                    string folder = Path.Combine(drive.RootDirectory.FullName, launcher, name);
                    if (Directory.Exists(folder))
                        folders.Add(folder);
                }
            }
        }

        var result = new List<GameInstallation>();
        foreach (var path in settings.GameFolders ?? [])
        {
            if (path.Kind != GameKind.Unknown && TryCreate(path.Folder, path.Kind, path.Platform) is { } install)
                result.Add(install);
        }
        result.AddRange(settings.CoreInstallations);
        if (settings.LastGameFolder is { } last && settings.LastGameKind is { } lastKind &&
            TryCreate(last, lastKind, settings.LastGamePlatform) is { } lastInstall)
            result.Add(lastInstall);
        if (settings.DefaultGameFolder is { } preferred && settings.DefaultGameKind is { } preferredKind &&
            TryCreate(preferred, preferredKind, settings.DefaultGamePlatform) is { } preferredInstall)
            result.Add(preferredInstall);
        foreach (var folder in folders)
        {
            var found = TryCreate(folder);
            if (found != null)
                result.Add(found);
        }
        return result.GroupBy(game => (game.Kind, game.ArchivePlatform))
            .SelectMany(group => group.DistinctBy(game => game.Folder, StringComparer.OrdinalIgnoreCase))
            .OrderBy(game => game.Title).ToList();
    }

    public static GameInstallation? TryCreate(string folder, GameKind requiredKind = GameKind.Unknown,
        Rpf7Platform? requiredPlatform = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            return null;
        if (requiredKind == GameKind.GtaVConsole || requiredPlatform is not (null or Rpf7Platform.Pc))
            return requiredKind is GameKind.Unknown or GameKind.GtaVConsole
                ? ConsoleGameFolder.TryCreate(folder, requiredPlatform) : null;
        if (requiredKind == GameKind.GtaVi)
            return XboxSeriesGameFolder.TryCreate(folder);
        var matches = Editions.Where(edition => requiredKind == GameKind.Unknown || edition.Kind == requiredKind);
        foreach (var (exe, title, _, _) in matches)
        {
            if (File.Exists(Path.Combine(folder, exe)))
                return Create(folder, exe, title);
        }
        foreach (var (exe, title, kind, _) in matches.Where(edition => edition.Kind is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3))
        {
            string subFolder = Path.Combine(folder, kind == GameKind.MaxPayne3 ? "Max Payne 3" : Path.GetFileNameWithoutExtension(exe));
            if (File.Exists(Path.Combine(subFolder, exe)))
                return Create(subFolder, exe, title);
        }
        return requiredKind == GameKind.Unknown && requiredPlatform == null
            ? XboxSeriesGameFolder.TryCreate(folder) ?? ConsoleGameFolder.TryCreate(folder) : null;
    }

    static GameInstallation Create(string folder, string exe, string title) =>
        new(title, "Windows", Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), exe);

    internal static IEnumerable<string> FindSteamInstallFolders(string steamRoot)
    {
        if (!Path.IsPathFullyQualified(steamRoot))
            yield break;
        var libraries = ReadSteamValues(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), "path")
            .Prepend(steamRoot).Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string library in libraries)
        {
            string apps = Path.Combine(library, "steamapps");
            foreach (var edition in Editions)
            {
                string? install = ReadSteamValues(Path.Combine(apps, $"appmanifest_{edition.SteamAppId}.acf"), "installdir").FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(install) && install != "." && install != ".." &&
                    install.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                    yield return Path.Combine(apps, "common", install);
            }
        }
    }

    static IEnumerable<string> ReadSteamValues(string path, string key)
    {
        string contents;
        try
        {
            if (!File.Exists(path))
                return [];
            contents = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        // The library list and install manifests use one quoted declaration per line and escape Windows backslashes.
        string pattern = $"^\\s*\"{key}\"[ \\t]+\"([^\"\\r\\n]+)\"";
        return Regex.Matches(contents, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .Select(match => match.Groups[1].Value.Replace("\\\\", "\\"));
    }

    public static GameInstallation? Browse(Window owner, string? initialFolder = null, GameKind requiredKind = GameKind.Unknown,
        Rpf7Platform? requiredPlatform = null, GameKind preferredKind = GameKind.Unknown, Rpf7Platform? preferredPlatform = null,
        IReadOnlyList<GameKind>? compatibleGames = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = InterfaceLocalization.Text("Ui.Game.Browse"),
            InitialDirectory = initialFolder ?? "",
        };
        if (dialog.ShowDialog(owner) != true)
            return null;
        GameInstallation? game;
        if (requiredKind == GameKind.Unknown && compatibleGames != null)
            game = compatibleGames.Select(kind => TryCreate(dialog.FolderName, kind, requiredPlatform)).FirstOrDefault(install => install != null);
        else if (requiredKind == GameKind.Unknown && preferredKind != GameKind.Unknown)
            game = TryCreate(dialog.FolderName, preferredKind, preferredPlatform) ?? TryCreate(dialog.FolderName, requiredKind, requiredPlatform);
        else
            game = TryCreate(dialog.FolderName, requiredKind, requiredPlatform);
        if (game == null)
        {
            var message = requiredKind == GameKind.Unknown ? InterfaceLocalization.Text("Ui.Game.SetupChoose")
                : string.Format(InterfaceLocalization.Text("Ui.Game.SetupRequired"), requiredKind switch
                {
                    GameKind.GtaVConsole => ConsoleGameFolder.Title(requiredPlatform),
                    GameKind.GtaVi => $"{XboxSeriesGameFolder.Title} ({XboxSeriesGameFolder.Platform})",
                    _ => Editions.First(edition => edition.Kind == requiredKind).Title,
                });
            AppMessageBox.Show(owner, message, InterfaceLocalization.Text("Ui.Game.PickerTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        return game;
    }
}
