using System.Globalization;
using System.IO;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    CancellationTokenSource? gta6NameBuild;
    // Names archives as they are opened; cancelled with the game.
    CancellationTokenSource? gta6ArchiveNaming;
    // Archives waiting to be named; the one listed last (the one being looked at) goes first.
    readonly List<Rpf9ArchiveNode> gta6NamingQueue = [];
    bool gta6Naming;
    // The archive being named, stopped when another is listed so that one goes first.
    CancellationTokenSource? gta6NamingCurrent;
    // Archives named before the install's strings were read, which are named again with them.
    readonly HashSet<Rpf9ArchiveNode> gta6NamingAgain = [];
    readonly HashSet<string> gta6NamedArchives = new(StringComparer.OrdinalIgnoreCase);
    bool gta6NamesSaveQueued;
    // Paths found while the browser was busy, shown once it is idle.
    bool gta6NamesPending;

    /// <summary>
    /// Makes the real archive paths available for the open GTA VI game: the table keeps paths only as hashes, so OpenSix
    /// uses the list it saved before, names each archive's entries as it is opened (see <see cref="NameGta6Archive"/>)
    /// and, until the list covers the whole install, builds it from the user's own game files in the background.
    /// </summary>
    void EnsureGta6Names()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys || KeyStore.PendingRpf9Names != null)
            return;
        if (KeyStore.Rpf9Names == null)
            LoadGta6Names(game, keys);
        else
            BuildGta6NamesIfPartial(game, keys);
    }

    /// <summary>
    /// Loads the saved list in the background (about a million paths), showing the step over the browser. Archives
    /// opened meanwhile wait for it, as they need it for their entries' names.
    /// </summary>
    async void LoadGta6Names(GameInstallation game, Rpf9Keys keys)
    {
        string cache = Rpf9Names.DefaultFile;
        using var step = ShowLoading("Ui.Loading.Names");
        var reporter = new Progress<double>(fraction => step.Progress = Math.Max(step.Progress ?? 0, fraction));
        var load = Task.Run(() =>
        {
            // A list saved with another format is only a start: the build below completes it.
            int version = Rpf9Names.SavedVersion(cache);
            var saved = version > 0 ? Rpf9Names.TryLoad(cache, reporter) : new Rpf9Names();
            if (version != Rpf9Names.Version)
                saved.IsPartial = true;
            return saved;
        });
        KeyStore.LoadRpf9Names(load);
        Rpf9ArchiveNamer.UseInstall(game.Folder);
        gta6ArchiveNaming = new CancellationTokenSource();
        Rpf9ArchiveNode.Listed -= OnGta6ArchiveListed;
        Rpf9ArchiveNode.Listed += OnGta6ArchiveListed;
        var saved = await load;
        Infrastructure.PerfLog.Mark($"GTA VI names loaded ({saved.Count:N0})");
        // The game was closed or switched while the list loaded.
        if (!ReferenceEquals(KeyStore.PendingRpf9Names, load))
            return;
        KeyStore.Rpf9Names = saved;
        _ = Task.Run(() => Rpf9ArchiveNamer.Prepare(saved));
        if (saved.Count > 0)
            ApplyGta6NamesWhenIdle();
        BuildGta6NamesIfPartial(game, keys);
    }

    void BuildGta6NamesIfPartial(GameInstallation game, Rpf9Keys keys)
    {
        if (gta6NameBuild != null || KeyStore.Rpf9Names is not { IsPartial: true } names || !Directory.Exists(game.Folder))
            return;
        BuildGta6Names(game, keys, names, Rpf9Names.DefaultFile);
    }

    /// <summary>Stops naming GTA VI archives, when the game or its keys change.</summary>
    void StopGta6Names()
    {
        gta6NameBuild?.Cancel();
        gta6NameBuild = null;
        gta6ArchiveNaming?.Cancel();
        gta6ArchiveNaming = null;
        Rpf9ArchiveNode.Listed -= OnGta6ArchiveListed;
        gta6NamingQueue.Clear();
        gta6NamingAgain.Clear();
        lock (gta6NamedArchives)
            gta6NamedArchives.Clear();
        KeyStore.Rpf9Names = null;
    }

    /// <summary>Builds the GTA VI path list off the UI thread, adding to the paths found so far.</summary>
    async void BuildGta6Names(GameInstallation game, Rpf9Keys keys, Rpf9Names names, string cache)
    {
        using var build = new CancellationTokenSource();
        gta6NameBuild = build;
        try
        {
            var reporter = new Progress<Rpf9NameProgress>(progress => StatusMessage = FormatGta6NameProgress(progress));
            var built = await Task.Run(() => Rpf9NameBuilder.Build(game.Folder, keys, names, reporter, build.Token), build.Token);
            if (!ReferenceEquals(Game, game) || !ReferenceEquals(KeyStore.Rpf9Names, names))
                return;
            names.AddRange(built);
            names.IsPartial = false;
            await Task.Run(() => names.Save(cache));
            ApplyGta6NamesWhenIdle();
            StatusMessage = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NamesBuilt"), names.Count);
        }
        catch (OperationCanceledException) when (build.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(Game, game))
                StatusMessage = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NamesFailed"), e.Message);
        }
        finally
        {
            if (ReferenceEquals(build, gta6NameBuild))
                gta6NameBuild = null;
        }
    }

    void OnGta6ArchiveListed(Rpf9ArchiveNode node)
    {
        // Archives listed by a background search are named from the UI thread, which owns the tree.
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnGta6ArchiveListed(node));
            return;
        }
        if (KeyStore.Rpf9Names is not { } names || gta6ArchiveNaming is not { } naming || !node.IsOpen)
            return;
        if (!node.Archive.Entries.Any(entry => entry.NameHash is ulong hash && !names.Contains(hash)))
            return;
        lock (gta6NamedArchives)
            if (!gta6NamedArchives.Add(Gta6ArchiveKey(node)))
                return;
        gta6NamingQueue.Add(node);
        if (!gta6Naming)
            NameGta6Archives(names, naming.Token);
        else
            gta6NamingCurrent?.Cancel();
    }

    async void NameGta6Archives(Rpf9Names names, CancellationToken cancellation)
    {
        gta6Naming = true;
        try
        {
            while (gta6NamingQueue.Count > 0 && !cancellation.IsCancellationRequested)
            {
                var node = gta6NamingQueue[^1];
                gta6NamingQueue.RemoveAt(gta6NamingQueue.Count - 1);
                await NameGta6Archive(node, names, cancellation);
            }
        }
        finally
        {
            gta6Naming = false;
        }
    }

    /// <summary>An archive's place in the install, which stays the same when it or its parents get their real names.</summary>
    static string Gta6ArchiveKey(Rpf9ArchiveNode node)
    {
        var parts = new List<string>();
        for (BrowserNode? at = node; at != null; at = at.Parent)
            if (at is Rpf9ArchiveNode archive)
            {
                parts.Add(archive.EntryIndex is int index ? "#" + index : archive.DisplayPath);
                if (archive.EntryIndex == null)
                    break;
            }
        parts.Reverse();
        return string.Join('/', parts);
    }

    /// <summary>
    /// Names an archive's entries in the background as it is opened (one archive at a time, the last listed first), then
    /// shows the paths found in place and keeps them for next time.
    /// </summary>
    async Task NameGta6Archive(Rpf9ArchiveNode node, Rpf9Names names, CancellationToken cancellation)
    {
        try
        {
            if (cancellation.IsCancellationRequested || !node.IsOpen)
                return;
            var archive = node.Archive;
            using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            gta6NamingCurrent = run;
            // While the install's strings are still being read, the archive is named from the rest at once, and again
            // with them after the others.
            bool early = Rpf9ArchiveNamer.IsReadingInstall && !gta6NamingAgain.Contains(node);
            int found = await Task.Run(() => Rpf9ArchiveNamer.Name(archive, names, run.Token, waitForInstall: !early), run.Token);
            if (early && gta6NamingAgain.Add(node))
                gta6NamingQueue.Insert(0, node);
            if (found == 0 || cancellation.IsCancellationRequested || !ReferenceEquals(KeyStore.Rpf9Names, names))
                return;
            ApplyGta6NamesWhenIdle();
            QueueGta6NamesSave(names);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && node.IsOpen)
        {
            // Another archive was opened: it goes first, and this one is named after the rest. What was found so far shows.
            gta6NamingQueue.Insert(0, node);
            ApplyGta6NamesWhenIdle();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The archive was closed or the game changed while it was being read; it is named again when next opened.
            lock (gta6NamedArchives)
                gta6NamedArchives.Remove(Gta6ArchiveKey(node));
        }
        finally
        {
            gta6NamingCurrent = null;
        }
    }

    /// <summary>Saves the list a few seconds after paths were found, once for a burst of archives.</summary>
    async void QueueGta6NamesSave(Rpf9Names names)
    {
        if (gta6NamesSaveQueued)
            return;
        gta6NamesSaveQueued = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (ReferenceEquals(KeyStore.Rpf9Names, names))
                await Task.Run(() => names.Save(Rpf9Names.DefaultFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            gta6NamesSaveQueued = false;
        }
    }

    void ApplyGta6NamesWhenIdle()
    {
        if (IsBusy)
            gta6NamesPending = true;
        else
            ApplyGta6Names();
    }

    void ApplyPendingGta6Names()
    {
        if (!gta6NamesPending)
            return;
        gta6NamesPending = false;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(ApplyGta6NamesWhenIdle);
    }

    /// <summary>
    /// Gives the open GTA VI archives the paths found since they were listed, renaming their entries in place, and keeps
    /// the folder being browsed in view: an archive that got its real name is found again by its place in its parent.
    /// </summary>
    void ApplyGta6Names()
    {
        var path = Current == null ? null : Gta6NodeSteps(Current);
        var renamed = new List<BrowserNode>();
        foreach (var root in Roots)
            ApplyGta6Names(root, renamed);
        if (renamed.Count == 0 || Current == null || path == null)
            return;
        if (!renamed.Any(node => ReferenceEquals(node, Current) || Current.Ancestors().Contains(node)))
            return;
        var node = FindGta6Node(path) ?? Current;
        current = null;
        Current = node;
        foreach (var ancestor in node.Ancestors())
            ancestor.IsExpanded = true;
        node.IsSelected = true;
    }

    static void ApplyGta6Names(BrowserNode node, List<BrowserNode> renamed)
    {
        if (node is Rpf9ArchiveNode archive && archive.ApplyNewNames())
        {
            renamed.Add(node);
            return;
        }
        if (node.LoadedChildren is { } children)
            foreach (var child in children.Where(child => child.IsContainer))
                ApplyGta6Names(child, renamed);
    }

    /// <summary>The way from a root to a node: nested archives by their entry, everything else by name.</summary>
    static List<(BrowserNode? Root, int? Entry, string Name)> Gta6NodeSteps(BrowserNode node)
    {
        var steps = new List<(BrowserNode?, int?, string)>();
        for (BrowserNode? at = node; at != null; at = at.Parent)
            steps.Add(at.Parent == null ? (at, null, at.Name) : (null, (at as Rpf9ArchiveNode)?.EntryIndex, at.Name));
        steps.Reverse();
        return steps;
    }

    static BrowserNode? FindGta6Node(List<(BrowserNode? Root, int? Entry, string Name)> steps)
    {
        BrowserNode? at = steps[0].Root;
        foreach (var (_, entry, name) in steps.Skip(1))
        {
            if (at == null)
                return null;
            var parent = at;
            at = entry is int index
                ? FindNestedArchive(parent, index)
                : parent.Children.FirstOrDefault(child => child.IsContainer && child.Name == name);
            if (at == null)
                return parent;
        }
        return at;
    }

    /// <summary>A nested archive by its entry, under its archive's folders (a real name may have put it in one).</summary>
    static Rpf9ArchiveNode? FindNestedArchive(BrowserNode parent, int index)
    {
        foreach (var child in parent.Children)
        {
            if (child is Rpf9ArchiveNode { EntryIndex: int entry } nested && entry == index)
                return nested;
            if (child.IsFolder && FindNestedArchive(child, index) is { } found)
                return found;
        }
        return null;
    }

    static string FormatGta6NameProgress(Rpf9NameProgress progress) => progress.Stage == Rpf9NameStage.Reading
        ? string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NamesReading"), progress.Fraction)
        : string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.NamesMatching"), progress.Named, progress.Total);
}
