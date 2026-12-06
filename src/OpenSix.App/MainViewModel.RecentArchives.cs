using System.Collections.ObjectModel;
using System.IO;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public ObservableCollection<RecentArchive> RecentArchives { get; } = [];

    void ReloadRecentArchives()
    {
        RecentArchives.Clear();
        foreach (var item in settings.GetRecentArchives(Game))
            RecentArchives.Add(item);
    }

    void RememberRecentArchive(BrowserNode node)
    {
        if (Game == null || node.LoadError != null || InnermostArchive(node) is not { IsOpen: true })
            return;
        var path = node.Ancestors().Prepend(node).OfType<BrowserArchiveNode>()
            .FirstOrDefault(archive => archive.DiskPath != null)?.DiskPath;
        if (path == null)
            return;

        var archives = settings.GetRecentArchives(Game);
        int index = archives.FindIndex(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index == 0)
            return;
        var item = index >= 0 ? archives[index] : new RecentArchive(path);
        if (index >= 0)
            archives.RemoveAt(index);
        archives.Insert(0, item);
        AppSettings.TrimRecentArchives(archives);
        settings.Save();
        ReloadRecentArchives();
    }

    /// <summary>Lists a folder or archive opened from disk in the game picker's Recent list, with the selected game.</summary>
    void RememberRecentLocation(string path)
    {
        if (Game is not { } game || BrowserPath.GetFullPath(path) is not { } full)
            return;
        RecentLocationKind? kind = Directory.Exists(full) ? RecentLocationKind.Folder :
            File.Exists(full) && LegacyArchive.IsArchiveName(full) ? RecentLocationKind.Archive : null;
        if (kind == null)
            return;
        settings.RememberRecentLocation(kind.Value, full, game);
        settings.Save();
    }

    void ToggleRecentPin(RecentArchive item)
    {
        var archives = settings.GetRecentArchives(Game);
        int index = archives.FindIndex(candidate => string.Equals(candidate.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return;
        archives[index] = archives[index] with { IsPinned = !archives[index].IsPinned };
        settings.Save();
        ReloadRecentArchives();
    }
}
