using System.IO;
using System.Text.Json.Serialization;

namespace OpenSix.App.Services;

public sealed record RecentArchive(string Path, bool IsPinned = false)
{
    [JsonIgnore]
    public string Name => System.IO.Path.GetFileName(Path) ?? "";
}

public sealed partial class AppSettings
{
    const int RecentArchiveLimit = 15;

    internal List<RecentArchive> GetRecentArchives(GameInstallation? game)
    {
        string scope = game == null ? "Standalone" : GameSettingsScope(game);
        RecentArchivesByGame ??= [];
        if (!RecentArchivesByGame.TryGetValue(scope, out var archives) || archives == null)
            RecentArchivesByGame[scope] = archives = game != null ? CoreProfile?.ReadRecentArchives(game) ?? [] : [];
        return archives;
    }

    internal void MigrateRecentArchives(GameInstallation selected)
    {
        if (RecentArchives is not { Count: > 0 })
            return;

        var games = GameInstallations.Detect(this);
        var previous = GameInstallations.Find(games, LastGameFolder, LastGameKind, LastGamePlatform) ?? selected;
        var installations = games.Append(selected).OrderByDescending(install => install.Folder.Length)
            .ThenByDescending(install => install == previous).ToArray();
        var paths = RecentArchives.Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            .Select(path => (Path: path, Game: installations.FirstOrDefault(game => IsInGameFolder(path, game.Folder)) ?? previous));

        foreach (var scope in paths.GroupBy(item => GameSettingsScope(item.Game)))
        {
            var archives = GetRecentArchives(scope.First().Game);
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var combined = new List<RecentArchive>();
            foreach (var (path, _) in scope)
            {
                if (!known.Add(path))
                    continue;
                combined.Add(archives.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) ?? new RecentArchive(path));
            }
            combined.AddRange(archives.Where(item => known.Add(item.Path)));
            TrimRecentArchives(combined);
            archives.Clear();
            archives.AddRange(combined);
        }
        RecentArchives.Clear();
    }

    static bool IsInGameFolder(string path, string folder)
    {
        string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static void TrimRecentArchives(List<RecentArchive> archives)
    {
        while (archives.Count > RecentArchiveLimit)
        {
            int oldest = archives.FindLastIndex(item => !item.IsPinned);
            if (oldest < 0)
                break;
            archives.RemoveAt(oldest);
        }
    }
}
