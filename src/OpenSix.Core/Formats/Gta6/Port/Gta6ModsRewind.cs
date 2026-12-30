using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Lets one owner rebuild what it appended to an archive copy without breaking the others'. Every owner's data is appended
/// to the archive file and its manifest lines hold absolute offsets, so cutting the file back to rebuild one owner would
/// leave the others' lines pointing at whatever comes there next. <see cref="Begin"/> takes the other owners' data that lies
/// past the rebuilding owner's out of the file, drops the rebuilding owner's lines there and cuts the file back to where its
/// data started; the owner appends anew; <see cref="Finish"/> (or <see cref="Dispose"/>, when the rebuild failed) appends
/// the others' data again and rewrites their lines' offsets (<see cref="Rpf9PayloadRange.WithOffset"/>). What was taken out
/// is kept under <see cref="Gta6ModsPaths.Rewind"/> until then, so an interrupted rebuild is finished the next time the
/// mods folder is used (<see cref="Recover"/>). <see cref="BeginKeepingOld"/> also puts the rebuilding owner's own old data
/// and lines back when its rebuild failed or was interrupted.
/// </summary>
public sealed class Gta6ModsRewind : IDisposable
{
    sealed record Survivor(string Owner, string Line, string Blob, long Start, long Length, long NestedStart);

    // The rebuilding owner's manifest file as it was (no sections: it had none), and its data past the cut.
    sealed record Old(string Owner, Rpf9ManifestLayer Layer, List<Rpf9ManifestSection> Sections, List<Survivor> Data);

    sealed record Going(string Owner, string Line);

    // Direct: the archive has no copy (Rpf9Overlay). Nothing is cut or moved there, as data keeps its place.
    // Uncut: the rebuilding owners' lines past the cut, for as long as they aren't all gone and the archive isn't cut back.
    sealed record Journal(string Archive, long Cut, List<Survivor> Survivors, Old? Old = null, bool Direct = false, List<Going>? Uncut = null);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly string modsFolder;
    Journal journal;
    bool finished;

    Gta6ModsRewind(string modsFolder, Journal journal) => (this.modsFolder, this.journal) = (modsFolder, journal);

    /// <summary>Where the rebuilding owner's data started; the archive now ends there.</summary>
    public long Cut => journal.Cut;

    /// <summary>
    /// Takes the other owners' data past <paramref name="isRebuilding"/>'s out of <paramref name="archivePath"/> and cuts the
    /// file back to where the rebuilding owner's data started (nothing is cut when it has none there yet). With several
    /// rebuilding owners the others' data is moved once, not once for each of them.
    /// </summary>
    public static Gta6ModsRewind Begin(string modsFolder, Rpf9Keys keys, string archivePath, Func<string, bool> isRebuilding) =>
        Begin(modsFolder, keys, archivePath, isRebuilding, null);

    /// <summary>
    /// <see cref="Begin"/> for one owner whose old data and lines come back unless <see cref="Finish"/> is reached: a failed
    /// or interrupted rebuild leaves its mod as it was.
    /// </summary>
    public static Gta6ModsRewind BeginKeepingOld(string modsFolder, Rpf9Keys keys, string archivePath, string owner) =>
        Begin(modsFolder, keys, archivePath, o => o == owner, owner);

    static Gta6ModsRewind Begin(string modsFolder, Rpf9Keys keys, string archivePath, Func<string, bool> isRebuilding, string? keptOwner)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var starts = NestedStarts(archivePath, keys);
        long dataEnd = Rpf9Redirect.DataEnd(archivePath);
        var files = Rpf9Manifest.Read(modsFolder);
        bool direct = Rpf9Overlay.IsDirect(archivePath);
        var placed = files.SelectMany(file => file.Lines.Select(line => (file.Owner, Line: line, Range: Locate(line, starts))))
            .Where(x => x.Range is { } range && range.Start + range.Length <= dataEnd).ToList();
        // (Not lines pointing at the game's own data, which every archive starts with.)
        long cut = placed.Where(x => isRebuilding(x.Owner)).Select(x => x.Range!.Value.Start).DefaultIfEmpty(dataEnd).Min();

        string folder = Path.Combine(modsFolder, Gta6ModsPaths.Rewind);
        Directory.CreateDirectory(folder);
        List<Survivor> TakeOut(Func<string, bool> isTaken, string prefix)
        {
            var taken = new List<Survivor>();
            using var input = File.OpenRead(archivePath);
            foreach (var shared in placed.Where(x => isTaken(x.Owner) && x.Range!.Value.Start >= cut).GroupBy(x => x.Range!.Value.Start).OrderBy(g => g.Key))
            {
                var (start, length, nested) = shared.First().Range!.Value;
                string blob = $"{prefix}{taken.Count:D5}.bin";
                var data = new byte[length];
                input.Position = start;
                input.ReadExactly(data);
                File.WriteAllBytes(Path.Combine(folder, blob), data);
                taken.AddRange(shared.Select(x => new Survivor(x.Owner, x.Line, blob, start, length, nested)));
            }
            return taken;
        }
        var survivors = direct ? [] : TakeOut(owner => !isRebuilding(owner), "");
        Old? old = null;
        if (keptOwner != null)
        {
            var file = files.FirstOrDefault(f => f.Owner == keptOwner);
            old = new Old(keptOwner, file == null ? Rpf9ManifestLayer.User : Rpf9Manifest.LayerOf(file.Path), [.. file?.Sections ?? []],
                direct ? [] : TakeOut(owner => owner == keptOwner, "old"));
        }
        var going = files.Where(file => isRebuilding(file.Owner)).SelectMany(file => file.Lines.Where(line => Locate(line, starts) is { } range && range.Start >= cut)
            .Select(line => new Going(file.Owner, line))).ToList();
        var journal = new Journal(Path.GetFullPath(archivePath), cut, survivors, old, direct, going);
        Save(folder, journal);
        return new Gta6ModsRewind(modsFolder, CutBack(modsFolder, journal, files));
    }

    // The rebuilding owner's lines past the cut go first: should its rebuild fail, its mod is missing, not pointing at
    // someone else's data.
    static Journal CutBack(string modsFolder, Journal journal, IReadOnlyList<Rpf9ManifestFile> files)
    {
        var going = journal.Uncut!.ToLookup(line => line.Owner, line => line.Line);
        foreach (var file in files.Where(file => file.Lines.Any(going[file.Owner].Contains)))
        {
            var stale = going[file.Owner].ToHashSet();
            Rpf9Manifest.Write(modsFolder, Rpf9Manifest.LayerOf(file.Path), file.Owner,
                file.Sections.Select(section => new Rpf9ManifestSection(section.Group, [.. section.Lines.Where(line => !stale.Contains(line))])), files);
        }
        if (!journal.Direct)
            Rpf9Redirect.Truncate(journal.Archive, journal.Cut);
        journal = journal with { Uncut = null };
        Save(Path.Combine(modsFolder, Gta6ModsPaths.Rewind), journal);
        return journal;
    }

    // Stopped after the first of the lines went, their data would stay in the archive with nothing pointing at it; before
    // that, everything is as it was.
    static bool IsHalfCut(string modsFolder, Journal journal)
    {
        if (journal.Uncut == null)
            return false;
        var lines = Rpf9Manifest.Read(modsFolder).SelectMany(file => file.Lines.Select(line => new Going(file.Owner, line))).ToHashSet();
        return journal.Uncut.Any(line => !lines.Contains(line));
    }

    /// <summary>Puts the other owners' data back after the rebuilt owner's and points their lines at it.</summary>
    public void Finish()
    {
        if (finished)
            return;
        if (journal.Old != null)
        {
            // From here on the rebuilt data stays, also when putting the others' back is interrupted.
            journal = journal with { Old = null };
            Save(Path.Combine(modsFolder, Gta6ModsPaths.Rewind), journal);
        }
        PutBack();
    }

    /// <summary>
    /// Puts the other owners' data back even when the rebuild failed, and the rebuilding owner's old data after
    /// <see cref="BeginKeepingOld"/>.
    /// </summary>
    public void Dispose()
    {
        if (!finished)
            PutBack();
    }

    void PutBack()
    {
        Restore(modsFolder, journal);
        finished = true;
    }

    static void Save(string folder, Journal journal) => WholeFile.Write(Path.Combine(folder, "journal.json"), JsonSerializer.Serialize(journal, Json));

    /// <summary>Finishes a rebuild that was interrupted (the journal of <see cref="Begin"/> is still there).</summary>
    public static void Recover(string modsFolder)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.Rewind, "journal.json");
        if (File.Exists(path) && JsonSerializer.Deserialize<Journal>(File.ReadAllText(path), Json) is { } journal)
            Restore(modsFolder, journal);
    }

    // Each survivor still in place (its bytes where they were: nothing was cut there) keeps its line; the others are
    // appended again and their lines moved. Old data to keep goes back in place of what its owner appended since. Safe to
    // run twice.
    static void Restore(string modsFolder, Journal journal)
    {
        string folder = Path.Combine(modsFolder, Gta6ModsPaths.Rewind);
        var moved = new Dictionary<string, Dictionary<string, string>>();
        var editsMoved = new Dictionary<string, (string Line, long At)>();
        var editOwners = Gta6ModsEdits.Owners(modsFolder);
        if (IsHalfCut(modsFolder, journal))
            journal = CutBack(modsFolder, journal, Rpf9Manifest.Read(modsFolder));
        if (journal.Old != null && !journal.Direct)
            Rpf9Redirect.Truncate(journal.Archive, journal.Cut);
        foreach (var shared in journal.Survivors.Concat(journal.Old?.Data ?? []).GroupBy(s => s.Blob).OrderBy(g => g.First().Start))
        {
            var first = shared.First();
            var data = File.ReadAllBytes(Path.Combine(folder, first.Blob));
            if (StillThere(journal.Archive, first.Start, data))
                continue;
            long at = Rpf9Redirect.Append(journal.Archive, data, Rpf9PayloadRange.RecordOf(first.Line), first.NestedStart);
            foreach (var survivor in shared)
            {
                string line = Rpf9PayloadRange.WithOffset(survivor.Line, at - survivor.NestedStart);
                if (!moved.TryGetValue(survivor.Owner, out var lines))
                    moved[survivor.Owner] = lines = [];
                lines[survivor.Line] = line;
                if (survivor.Owner == Gta6ModsEdits.Owner || editOwners.Contains(survivor.Owner))
                    editsMoved[survivor.Line] = (line, at);
            }
        }
        if (journal.Old is { } old)
        {
            moved.Remove(old.Owner, out var oldLines);
            Rpf9Manifest.Write(modsFolder, old.Layer, old.Owner, old.Sections.Select(section =>
                new Rpf9ManifestSection(section.Group, [.. section.Lines.Select(line => oldLines?.GetValueOrDefault(line) ?? line)])));
        }
        Rpf9Manifest.ReplaceLines(modsFolder, moved);
        if (editsMoved.Count > 0)
            Gta6ModsEdits.Moved(modsFolder, editsMoved);
        if (journal.Direct)
            Rpf9Overlay.Collect(modsFolder);
        Gta6LooseFile.Collect(modsFolder);
        Directory.Delete(folder, recursive: true);
    }

    static bool StillThere(string archive, long start, byte[] data)
    {
        if (Rpf9Redirect.DataEnd(archive) < start + data.Length)
            return false;
        using var input = File.OpenRead(archive);
        var current = new byte[data.Length];
        input.Position = start;
        input.ReadExactly(current);
        return current.AsSpan().SequenceEqual(data);
    }

    /// <summary>
    /// Where each archive of a file starts in it: the file's own (0) and every archive stored in it as it is, by archive id.
    /// Throws an <see cref="InvalidDataException"/> for one that is damaged.
    /// </summary>
    public static IReadOnlyDictionary<ulong, long> NestedStarts(string archivePath, Rpf9Keys keys)
    {
        var starts = new Dictionary<ulong, long>();
        using var archive = Rpf9Archive.Open(archivePath, keys, salvage: false);
        starts[archive.Header.ArchiveId] = 0;
        using var input = Rpf9Overlay.OpenRead(archivePath);
        var head = new byte[Rpf9Header.Size];
        foreach (var entry in archive.Entries.Where(e => e.IsArchive && e.Compression == Rpf9Compression.None && !e.IsEncrypted))
        {
            input.Position = entry.Offset;
            if (input.Read(head) == head.Length && Rpf9Header.HasMagic(head))
                starts.TryAdd(Rpf9Header.Parse(head).ArchiveId, entry.Offset);
        }
        return starts;
    }

    /// <summary>Where a line's data is in the file whose archives start at <paramref name="starts"/>; null when it is in another file.</summary>
    static (long Start, long Length, long NestedStart)? Locate(string line, IReadOnlyDictionary<ulong, long> starts) =>
        Rpf9PayloadRange.Of(line) is { } range && starts.TryGetValue(range.ArchiveId, out long nested)
            ? (nested + range.Offset, range.Length, nested)
            : null;

    /// <summary>
    /// What is wrong with these archive files: one that can't be read, and with the lines' data in them: data past the file's
    /// end (cut off by someone), and two lines' data overlapping (one written over the other). Empty when all is well. (What an
    /// archive had before a copy was put over it isn't in that: <see cref="Gta6LegacyCopies.PutOver"/>.)
    /// </summary>
    /// <param name="read">Told of each that could be read, and how many lines have data in it.</param>
    public static IReadOnlyList<string> Validate(string modsFolder, Rpf9Keys keys, IEnumerable<string> archivePaths, Action<string, int>? read = null)
    {
        var problems = new List<string>();
        var files = Rpf9Manifest.Read(modsFolder);
        foreach (string archive in archivePaths.Where(Rpf9Overlay.Exists))
        {
            problems.AddRange(Rpf9Overlay.Problems(archive));
            if (!Rpf9Overlay.IsReadable(archive))
                continue;
            IReadOnlyDictionary<ulong, long> starts;
            try
            {
                starts = NestedStarts(archive, keys);
            }
            catch (Exception error) when (error is InvalidDataException or IOException)
            {
                problems.Add(error.Message);
                continue;
            }
            long dataEnd = Rpf9Redirect.DataEnd(archive);
            var located = files.Where(file => !File.Exists(archive) || !file.Names(Path.GetRelativePath(modsFolder, archive)))
                .SelectMany(file => file.Lines.Select(line => (file.Owner, Range: Locate(line, starts)))).Where(x => x.Range != null).ToList();
            read?.Invoke(archive, located.Count);
            var ranges = located.Select(x => (x.Owner, Start: x.Range!.Value.Start, End: x.Range.Value.Start + x.Range.Value.Length))
                .DistinctBy(x => (x.Start, x.End)).OrderBy(x => x.Start).ToList();
            string name = Path.GetFileName(archive);
            foreach (var range in ranges.Where(r => r.End > dataEnd))
                problems.Add($"{name}: {range.Owner}'s data at 0x{range.Start:X} runs past the end of the file's data (0x{dataEnd:X}).");
            for (int i = 1; i < ranges.Count; i++)
                if (ranges[i].Start < ranges[i - 1].End)
                    problems.Add($"{name}: {ranges[i].Owner}'s data at 0x{ranges[i].Start:X} overlaps {ranges[i - 1].Owner}'s at 0x{ranges[i - 1].Start:X}.");
        }
        return problems;
    }
}
