using OpenSix.Core.Archives;

namespace OpenSix.App.Services;

public sealed record PackageInstallerDimensions(double Width, double Height);
public sealed record WadActorPreference(string ArchivePath, string? EntryName);

public sealed class IvAnimationViewportPreferences
{
    public ViewportSettings Viewport { get; set; } = new() { SidebarWidth = 204 };
    public bool FreeCamera { get; set; }
}

public sealed partial class AppSettings
{
    public Dictionary<string, SearchArea> GlobalSearchAreasByGame { get; set; } = [];
    public Dictionary<string, PackageInstallerDimensions> PackageInstallerSizesByGame { get; set; } = [];
    public Dictionary<string, WadActorPreference> WadActorsByGame { get; set; } = [];
    public Dictionary<string, IvAnimationViewportPreferences> IvAnimationViewportsByGame { get; set; } = [];
    public Dictionary<string, ViewportSettings> IvPlacementViewportsByGame { get; set; } = [];

    internal ViewportSettings GetIvPlacementViewport(GameInstallation game)
    {
        IvPlacementViewportsByGame ??= [];
        string scope = GameSettingsScope(game);
        if (IvPlacementViewportsByGame.TryGetValue(scope, out var viewport) && viewport != null)
            return viewport;
        viewport = CoreProfile?.ReadIvPlacementViewport(game) ?? new ViewportSettings { SidebarWidth = 240, ShowGrid = false };
        IvPlacementViewportsByGame[scope] = viewport;
        return viewport;
    }

    internal IvAnimationViewportPreferences GetIvAnimationViewport(GameInstallation game)
    {
        IvAnimationViewportsByGame ??= [];
        string scope = GameSettingsScope(game);
        if (IvAnimationViewportsByGame.TryGetValue(scope, out var preferences) && preferences?.Viewport != null)
            return preferences;
        preferences = CoreProfile?.ReadIvAnimationViewport(game) ?? new IvAnimationViewportPreferences();
        IvAnimationViewportsByGame[scope] = preferences;
        return preferences;
    }

    internal WadActorPreference? GetWadActor(GameInstallation game) =>
        WadActorsByGame?.GetValueOrDefault(GameSettingsScope(game));

    internal void RememberWadActor(GameInstallation game, WadActorPreference choice)
    {
        WadActorsByGame ??= [];
        WadActorsByGame[GameSettingsScope(game)] = choice;
        Save();
    }

    internal SearchArea GetGlobalSearchArea(GameInstallation game) =>
        GlobalSearchAreasByGame?.TryGetValue(GameSettingsScope(game), out var area) == true
            ? area : CoreProfile?.ReadGlobalSearchArea(game) ?? SearchArea.Everywhere;

    internal void RememberGlobalSearchArea(GameInstallation game, SearchArea area)
    {
        GlobalSearchAreasByGame ??= [];
        GlobalSearchAreasByGame[GameSettingsScope(game)] = area;
        Save();
    }

    internal PackageInstallerDimensions? GetPackageInstallerSize(GameInstallation game) =>
        PackageInstallerSizesByGame?.GetValueOrDefault(GameSettingsScope(game)) ?? CoreProfile?.ReadPackageInstallerSize(game);

    internal void RememberPackageInstallerSize(GameInstallation game, PackageInstallerDimensions size)
    {
        PackageInstallerSizesByGame ??= [];
        PackageInstallerSizesByGame[GameSettingsScope(game)] = size;
        Save();
    }
}
