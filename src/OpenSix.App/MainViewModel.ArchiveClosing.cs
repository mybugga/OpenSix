using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    DiskFolderNode? GameFolderRoot => Game != null && Roots.FirstOrDefault() is DiskFolderNode root ? root : null;

    /// <summary>Folders opened with Open folder (or Open user documents). The game folder stays, as in OpenIV.</summary>
    IEnumerable<DiskFolderNode> OpenedFolders() => Roots.OfType<DiskFolderNode>().Where(folder => folder != GameFolderRoot);

    /// <summary>Keeps the game folder on top and starts a "Recently opened" section at the first folder or archive after it.</summary>
    void MarkOpenedSection()
    {
        var first = Roots.FirstOrDefault(root => root != GameFolderRoot);
        foreach (var root in Roots)
            root.StartsOpenedSection = root == first;
    }

    static string? UserDocumentsPath(GameInstallation game) => game.IsConsole ? null : GameInstallations.UserDocumentsFolder(game.Kind);

    void CloseCurrentArchive()
    {
        if (CurrentArchive() is { } archive)
            CloseArchive(archive);
    }

    public void CloseArchive(BrowserArchiveNode archive)
    {
        if (IsBusy || !archive.IsAttached || !Roots.Contains(TreeRoot(archive)))
            return;

        var parent = archive.Parent;
        bool closingCurrent = Current == archive || Current?.Ancestors().Contains(archive) == true;
        if (closingCurrent)
        {
            SearchText = "";
            ShowAfterClosing(parent ?? Roots.FirstOrDefault(root => root != archive));
        }

        CloseArchiveBranch(archive);
        RemoveClosedHistory(node => InSameBranch(node, archive));
        if (closingCurrent && parent != null && Current == parent)
            RevealRequested?.Invoke(archive);
        CommandManager.InvalidateRequerySuggested();
    }

    void CloseAllArchives()
    {
        if (IsBusy)
            return;
        var archives = Roots.SelectMany(root => root.OpenArchiveBranches()).ToArray();
        if (archives.Length == 0)
            return;

        ShowAfterClosing(GameFolderRoot ?? Roots.OfType<DiskFolderNode>().FirstOrDefault());
        foreach (var archive in archives)
            CloseArchiveBranch(archive);
        RemoveClosedHistory(node => InnermostArchive(node) != null);
        CommandManager.InvalidateRequerySuggested();
    }

    void CloseAllFolders()
    {
        if (IsBusy)
            return;
        var folders = OpenedFolders().ToArray();
        if (folders.Length == 0)
            return;

        ShowAfterClosing((BrowserNode?)GameFolderRoot ?? Roots.OfType<BrowserArchiveNode>().FirstOrDefault());
        foreach (var folder in folders)
        {
            folder.CloseDetachedArchives();
            Roots.Remove(folder);
        }
        RemoveClosedHistory(node => folders.Any(folder => InSameBranch(node, folder)));
        CommandManager.InvalidateRequerySuggested();
    }

    void ShowAfterClosing(BrowserNode? destination)
    {
        if (destination == null)
            Current = null;
        else
            NavigateTo(destination, recordHistory: false);
    }

    void CloseArchiveBranch(BrowserArchiveNode archive)
    {
        archive.IsExpanded = false;
        archive.Reset();
        if (archive.Parent == null)
            Roots.Remove(archive);
    }

    static BrowserNode TreeRoot(BrowserNode node) => node.Ancestors().LastOrDefault() ?? node;

    static bool InSameBranch(BrowserNode node, BrowserNode branch) =>
        string.Equals(TreeRoot(node).DisplayPath, TreeRoot(branch).DisplayPath, StringComparison.OrdinalIgnoreCase) &&
        IsAtOrBelow(node.DisplayPath, branch.DisplayPath);

    void RemoveClosedHistory(Func<BrowserNode, bool> isClosed)
    {
        Prune(back);
        Prune(forward);

        void Prune(Stack<BrowserNode> history)
        {
            var remaining = history.Where(node => !isClosed(node)).Reverse().ToArray();
            history.Clear();
            foreach (var node in remaining)
                history.Push(node);
        }
    }
}
