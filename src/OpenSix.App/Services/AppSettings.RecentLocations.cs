using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.App.Services;

public enum RecentLocationKind
{
    Game,
    Folder,
    Archive,
}

/// <summary>
/// A game, folder or archive the user browsed, listed by the game picker. Folders and archives keep the game and platform
/// they were opened with, so the picker reopens them the same way.
/// </summary>
public sealed record RecentLocation(RecentLocationKind Kind, string Path, GameKind Game, Rpf7Platform Platform);

public sealed partial class AppSettings
{
    const int RecentLocationLimit = 10;

    /// <summary>
    /// What the game picker lists under Recent, newest first. Unlike the File menu's recent archives, which are kept for each
    /// game, this spans every game, so it also names the games themselves.
    /// </summary>
    public List<RecentLocation> RecentLocations { get; set; } = [];

    internal void RememberRecentLocation(RecentLocationKind kind, string path, GameInstallation game)
    {
        RecentLocations ??= [];
        path = System.IO.Path.TrimEndingDirectorySeparator(path);
        // A game is listed once for each platform; a folder or archive once, with the game it was last opened with.
        RecentLocations.RemoveAll(item => item.Kind == kind && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase) &&
            (kind != RecentLocationKind.Game || (item.Game == game.Kind && item.Platform == game.ArchivePlatform)));
        RecentLocations.Insert(0, new RecentLocation(kind, path, game.Kind, game.ArchivePlatform));
        if (RecentLocations.Count > RecentLocationLimit)
            RecentLocations.RemoveRange(RecentLocationLimit, RecentLocations.Count - RecentLocationLimit);
    }
}
