namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// What the lists of a mods folder (<see cref="Rpf9Manifest"/>) have the game read in place of archives' entries: for each
/// entry the line of the last list that names it, which the plugin lets win too. Entries that lists add aren't among them.
/// </summary>
public sealed class Rpf9Changes
{
    readonly Dictionary<ulong, Dictionary<int, (Rpf9Redirect Redirect, string Owner)>> byArchive = [];

    public static Rpf9Changes Of(IEnumerable<Rpf9ManifestFile> files)
    {
        var changes = new Rpf9Changes();
        foreach (var file in files)
            changes.Add(file.Lines, file.Owner);
        return changes;
    }

    /// <summary>What these lines of one owner change.</summary>
    public static Rpf9Changes Of(IEnumerable<string> lines, string owner)
    {
        var changes = new Rpf9Changes();
        changes.Add(lines, owner);
        return changes;
    }

    /// <summary>These changes, and those of <paramref name="below"/> to other entries.</summary>
    internal Rpf9Changes Over(Rpf9Changes? below)
    {
        if (below == null)
            return this;
        var changes = new Rpf9Changes();
        foreach (var (archive, entries) in below.byArchive.Concat(byArchive))
        {
            if (!changes.byArchive.TryGetValue(archive, out var all))
                changes.byArchive[archive] = all = [];
            foreach (var (record, change) in entries)
                all[record] = change;
        }
        return changes;
    }

    void Add(IEnumerable<string> lines, string owner)
    {
        foreach (string line in lines.Where(line => line.StartsWith("redirect ", StringComparison.Ordinal)))
            if (Parse(line) is { } redirect)
            {
                if (!byArchive.TryGetValue(redirect.ArchiveId, out var entries))
                    byArchive[redirect.ArchiveId] = entries = [];
                entries[redirect.RecordAt] = (redirect, owner);
            }
    }

    // (Lists written by hand can have lines that aren't right; the plugin skips them.)
    static Rpf9Redirect? Parse(string line)
    {
        try
        {
            return Rpf9Redirect.Parse(line);
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The changes in the archive with this id, by where the entries' records are in its table; null when there are none.</summary>
    internal IReadOnlyDictionary<int, (Rpf9Redirect Redirect, string Owner)>? In(ulong archiveId) => byArchive.GetValueOrDefault(archiveId);
}
