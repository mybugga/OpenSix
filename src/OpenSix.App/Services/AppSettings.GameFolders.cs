using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.App.Services;

public sealed record GameFolderPreference(GameKind Kind, Rpf7Platform Platform, string Folder);

public sealed partial class AppSettings
{
    public Dictionary<string, string> LastOpenedFoldersByGame { get; set; } = [];
    public string? LastArchiveExportFolder { get; set; }

    static string GameSettingsScope(GameInstallation game) => $"{game.Kind}-{game.ArchivePlatform}";

    internal string? LastOpenedFolder(GameInstallation? game) =>
        LastOpenedFoldersByGame?.GetValueOrDefault(game == null ? "Standalone" : GameSettingsScope(game));

    internal void RememberOpenedFolder(GameInstallation? game, string folder)
    {
        LastOpenedFoldersByGame ??= [];
        LastOpenedFoldersByGame[game == null ? "Standalone" : GameSettingsScope(game)] = folder;
        Save();
    }

    internal string? SavedGameFolder(GameKind kind, Rpf7Platform? platform) =>
        (GameFolders ?? []).FirstOrDefault(game => game.Kind == kind && (platform == null || game.Platform == platform))?.Folder;

    internal void RememberGameFolder(GameInstallation game)
    {
        GameFolders ??= [];
        var previous = GameFolders.FirstOrDefault(entry => entry.Kind == game.Kind && entry.Platform == game.ArchivePlatform);
        var native = CoreInstallations.FirstOrDefault(entry => entry.Kind == game.Kind && entry.ArchivePlatform == game.ArchivePlatform);
        bool defaultPlatform = DefaultGamePlatform == null || DefaultGamePlatform == game.ArchivePlatform;
        bool defaultGame = DefaultGameKind == game.Kind && defaultPlatform;
        if (defaultGame || (DefaultGameKind is null or GameKind.Unknown && defaultPlatform && DefaultGameFolder != null &&
            (string.Equals(previous?.Folder, DefaultGameFolder, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(native?.Folder, DefaultGameFolder, StringComparison.OrdinalIgnoreCase))))
        {
            DefaultGameFolder = game.Folder;
            DefaultGameKind = game.Kind;
            DefaultGamePlatform = game.ArchivePlatform;
        }
        GameFolders.RemoveAll(entry => entry.Kind == game.Kind && entry.Platform == game.ArchivePlatform);
        GameFolders.Insert(0, new GameFolderPreference(game.Kind, game.ArchivePlatform, game.Folder));
    }
}
