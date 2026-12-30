using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Makes what takes the place of Legacy copies (<see cref="Gta6LegacyCopies"/>): the mods' data in files of its own, the files
/// and textures that were changed inside the copies as edits (<see cref="Gta6ModsEdits.LegacyOwner"/>), and every list anew, under
/// <see cref="Gta6ModsPaths.LegacyNew"/>. Nothing that the mods folder has is changed by it. The copies can't be written to for
/// as long as it lives. What a list has for an archive that it names (<see cref="Rpf9ManifestFile.Archives"/>) isn't in the copy
/// of that, which was put over it later (<see cref="Gta6LegacyCopies.PutOver"/>): it stays as it is.
/// </summary>
sealed class Gta6LegacyConversion(string game, string mods, Rpf9Keys keys, List<string> log, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation) : IDisposable
{
    const int Block = 4 << 20, Page = 1 << 12, Readers = 6, MostNames = 10;
    const long Share = 64L << 20;

    // Whose changes count as the archives' own; their lists are made of the edits.
    static readonly string[] Below = [Gta6ModsEdits.LegacyOwner, Gta6PedImporter.Owner];

    /// <summary>One of the game's archives and its copy.</summary>
    /// <param name="Starts">Where each archive in it starts, by its id.</param>
    /// <param name="DataEnd">Where the copy's data ends.</param>
    /// <param name="Index">What the archive has once the copy is gone.</param>
    sealed record Pair(string Name, Rpf9Archive Own, Rpf9Archive Copy, SafeFileHandle OwnFile, SafeFileHandle CopyFile, IReadOnlyDictionary<ulong, long> Starts, long DataEnd,
        Rpf9Overlay.Index Index) : IDisposable
    {
        /// <summary>The files whose data isn't the game's: the archive in this one that each is in, its index, and its place.</summary>
        public List<(Rpf9Entry? Holder, int Index, long From, long To)> Changed { get; } = [];

        /// <summary>The lines whose data lies somewhere else now, with where that is.</summary>
        public Dictionary<string, (string Line, long At)> Moved { get; } = [];

        public void Dispose()
        {
            Own.Dispose();
            Copy.Dispose();
            OwnFile.Dispose();
            CopyFile.Dispose();
        }
    }

    readonly List<Pair> archives = [];
    readonly List<FileStream> held = [];
    readonly List<(string Name, string File, IReadOnlyList<Gta6LooseFile.Segment> Segments)> textures = [];
    readonly HashSet<string> gone = [];
    readonly Gta6ImportManifest import = Gta6ImportManifest.Load(mods);

    public void Dispose()
    {
        archives.ForEach(pair => pair.Dispose());
        held.ForEach(file => file.Dispose());
    }

    /// <summary>
    /// Finds what a copy has that the game's file doesn't. False, with nothing kept of it, when that can't be told
    /// (<see cref="Gta6LegacyCopies.ProblemOf"/>).
    /// </summary>
    /// <param name="read">Told how much more of the copies was read.</param>
    public bool Add(Gta6LegacyCopy copy, Action<long> read, long reach, long room)
    {
        if (Gta6LegacyCopies.ProblemOf(game, mods, copy) != Gta6LegacyProblem.None)
            return false;
        return Rpf9Archive.IsArchiveName(copy.Name) ? AddArchive(copy.Name, read, reach, room) : AddTextures(copy, read);
    }

    bool AddTextures(Gta6LegacyCopy copy, Action<long> read)
    {
        foreach (string file in copy.Files)
        {
            string path = Path.Combine(mods, file);
            held.Add(File.OpenRead(path));
            textures.Add((copy.Name, file, Gta6TexturePack.ChangesOf(Path.Combine(game, copy.Name), path, cancellation)!));
            read(held[^1].Length);
        }
        return true;
    }

    bool AddArchive(string name, Action<long> read, long reach, long room)
    {
        string own = Path.Combine(game, name), copy = Path.Combine(mods, name);
        var starts = Gta6ModsRewind.NestedStarts(own, keys);
        var pair = new Pair(name, Rpf9Archive.Open(own, keys, Rpf9Names.Shared()), Rpf9Archive.Open(File.OpenRead(copy), name, keys, Rpf9Names.Shared()),
            File.OpenHandle(own, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous),
            File.OpenHandle(copy, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous),
            starts, Rpf9Redirect.DataEnd(copy), Rpf9Overlay.Beside(mods, name, own, keys, reach, room));
        archives.Add(pair);
        long start = pair.Own.Header.PayloadStart, end = Math.Min(pair.Index.BaseDataEnd, pair.DataEnd);
        var differences = Differences(pair, start, end, read);
        read(RandomAccess.GetLength(pair.CopyFile) - (end - start));
        if (FindChanged(pair, pair.Own, 0, null, differences))
            return true;
        archives.Remove(pair);
        pair.Dispose();
        return false;
    }

    // Where the two files don't have the same bytes, to a page.
    List<(long From, long To)> Differences(Pair pair, long from, long to, Action<long> read)
    {
        var found = new ConcurrentBag<(long From, long To)>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = cancellation };
        SharedWork.Run(() => Parallel.ForEach(Partitioner.Create(from, to, Share), options, () => (new byte[Block], new byte[Block]), (share, _, buffers) =>
        {
            for (long at = share.Item1; at < share.Item2; at += Block)
            {
                cancellation.ThrowIfCancellationRequested();
                var own = buffers.Item1.AsSpan(0, (int)Math.Min(Block, share.Item2 - at));
                var copy = buffers.Item2.AsSpan(0, own.Length);
                Read(pair.OwnFile, own, at);
                Read(pair.CopyFile, copy, at);
                if (!own.SequenceEqual(copy))
                    for (int page = 0; page < own.Length; page += Page)
                    {
                        int length = Math.Min(Page, own.Length - page);
                        if (!own.Slice(page, length).SequenceEqual(copy.Slice(page, length)))
                            found.Add((at + page, at + page + length));
                    }
                read(own.Length);
            }
            return buffers;
        }, _ => { }));
        var joined = new List<(long From, long To)>();
        foreach (var (start, end) in found.Order())
            if (joined.Count > 0 && joined[^1].To == start)
                joined[^1] = (joined[^1].From, end);
            else
                joined.Add((start, end));
        return joined;
    }

    // The files that the differences are in, of an archive and of those in it. (Bytes that no file has don't matter.) False when
    // the table of one of them was changed, which the game doesn't take.
    static bool FindChanged(Pair pair, Rpf9Archive archive, long start, Rpf9Entry? holder, List<(long From, long To)> differences)
    {
        foreach (var entry in archive.Entries)
        {
            long from = start + entry.StoredAt, to = start + entry.Offset + entry.StoredSize;
            if (!IsIn(differences, from, to))
                continue;
            if (holder == null && entry is { IsArchive: true, Compression: Rpf9Compression.None, IsEncrypted: false })
            {
                using var nested = archive.OpenNested(entry);
                if (!IsSame(pair, from, from + nested.Header.PayloadStart) || !IsSame(pair, to - nested.Header.TrailerSize, to) || !FindChanged(pair, nested, from, entry, differences))
                    return false;
            }
            else if (!IsSame(pair, from, to))
                pair.Changed.Add((holder, entry.Index, from, to));
        }
        return true;
    }

    static bool IsIn(List<(long From, long To)> differences, long from, long to)
    {
        int first = 0, end = differences.Count;
        while (first < end)
        {
            int middle = (first + end) / 2;
            if (differences[middle].To > from)
                end = middle;
            else
                first = middle + 1;
        }
        return first < differences.Count && differences[first].From < to;
    }

    static bool IsSame(Pair pair, long from, long to)
    {
        for (long at = from; at < to; at += Block)
            if (!Read(pair.OwnFile, at, Math.Min(Block, to - at)).AsSpan().SequenceEqual(Read(pair.CopyFile, at, Math.Min(Block, to - at))))
                return false;
        return true;
    }

    static byte[] Read(SafeFileHandle file, long at, long length)
    {
        var data = new byte[length];
        Read(file, data, at);
        return data;
    }

    static void Read(SafeFileHandle file, Span<byte> data, long at)
    {
        for (int read; data.Length > 0; data = data[read..], at += read)
            if ((read = RandomAccess.Read(file, data, at)) == 0)
                throw new EndOfStreamException();
    }

    /// <summary>
    /// Writes everything that takes the copies' place, and checks that the game then reads the same as from them. Gives what has
    /// to be moved for it to count.
    /// </summary>
    public IReadOnlyList<Gta6LegacySwitch.Item> Prepare()
    {
        var files = Rpf9Manifest.Read(mods);
        var listed = Gta6ModsEdits.Load(mods);
        // (Those that aren't in a copy.)
        var staying = listed.GroupBy(edit => (edit.Archive, Gta6ModsEdits.OwnerOf(edit), edit.Waits)).Where(group => group.Key.Waits || Gta6ModsEdits.IsDirect(mods, group.First()))
            .SelectMany(group => group).ToList();
        var edits = listed.Except(staying).Select(OfTheGames).ToList();
        HashSet<string> LinesIn(Pair pair) => [.. files.Where(file => !file.Names(pair.Name)).SelectMany(file => file.Lines), .. edits.Select(edit => edit.Line)];
        Gta6ModsRoom.Need(mods, new Gta6SpaceNeed([], archives.Sum(pair => RangesOf(pair, LinesIn(pair)).Sum(range => range.Key.Length) + pair.Changed.Sum(file => 3 * (file.To - file.From)))
            + textures.SelectMany(texture => texture.Segments.Where(segment => segment.Path == Path.Combine(mods, texture.File))).Sum(segment => 2 * segment.Length)));
        foreach (var pair in archives)
        {
            progress?.Report(new($"Keeping what mods have in {pair.Name}", Gta6LegacyCopies.Compared));
            // A change below the mods is of no use for a file that has one there: nothing would show it. One from before the copy was
            // put over the archive is the older of the two, though.
            var taken = files.Where(file => Rpf9Manifest.LayerOf(file.Path) == Rpf9ManifestLayer.Base && !(file.Names(pair.Name) && Below.Contains(file.Owner)))
                .SelectMany(file => file.Lines).Select(Rpf9Manifest.EntryKey).ToHashSet();
            var elsewhere = Elsewhere(pair, edits);
            var changed = Changed(pair).Where(edit => !taken.Contains(Rpf9Manifest.EntryKey(edit.Line))).ToList();
            var keys = changed.Select(edit => Rpf9Manifest.EntryKey(edit.Line)).ToHashSet();
            staying.RemoveAll(edit => !edit.Waits && Below.Contains(Gta6ModsEdits.OwnerOf(edit)) && keys.Contains(Rpf9Manifest.EntryKey(edit.Line)));
            edits.AddRange(changed);
            Move(pair, LinesIn(pair), elsewhere);
            log.Add(Kept(pair.Name, pair.Index.Pieces.Sum(piece => piece.Length)));
            if (changed.Count > 0)
                log.Add(ChangedInside(pair.Name, "file", [.. changed.Select(edit => edit.Name)]));
        }
        var states = textures.Select(texture => (texture.Name, texture.File, State: Gta6LooseFile.StateOf(mods, Path.Combine(game, texture.Name), texture.Segments))).ToList();
        log.AddRange(states.GroupBy(texture => texture.Name).Select(copy => Kept(copy.Key, copy.SelectMany(texture => texture.State.Parts).Where(part => part.File != null)
            .DistinctBy(part => (part.File, part.Offset)).Sum(part => part.Length))));
        Check(states);
        var replaced = Gta6TextureEdits.Load(mods).ToList();
        var before = Gta6LooseFile.PutOver(mods);
        foreach (var texture in textures.Where(texture => texture.File == texture.Name))
        {
            cancellation.ThrowIfCancellationRequested();
            var missing = Gta6TextureEdits.NotIn(game, mods, texture.Name);
            var changed = Gta6TextureEdits.Unlisted(game, mods, texture.Name, texture.Segments, missing).ToList();
            replaced = [.. replaced.Select(edit => missing.Contains(edit) ? edit with { Waits = true } : edit), .. changed];
            if (changed.Count > 0)
                log.Add(ChangedInside(texture.Name, "texture", [.. changed.Select(edit => edit.Texture)]));
            if (missing.Count > 0)
                log.Add(NotInside(texture.Name, "texture", [.. missing.Select(edit => edit.Texture)]));
            if (before.Any(file => file.Name.Equals(texture.Name, StringComparison.OrdinalIgnoreCase) && file.Length > Gta6ModsRoom.LengthOf(Path.Combine(mods, texture.File))))
                log.Add($"{texture.Name}: textures that mods had added before aren't in the copy. Install one of those mods again, which brings back all of its kind.");
        }

        var now = archives.SelectMany(pair => pair.Moved).ToDictionary();
        foreach (var archive in edits.Where(edit => gone.Contains(edit.Line) && Gta6ModsEdits.IsUsers(Gta6ModsEdits.OwnerOf(edit))).GroupBy(edit => edit.Archive))
            log.Add(NotInside(archive.Key, "file", [.. archive.Select(edit => edit.Name)]));
        edits = [.. edits.Select(edit => gone.Contains(edit.Line) ? edit with { Waits = true } : now.TryGetValue(edit.Line, out var moved)
            ? edit with { Archive = Gta6ModsEdits.ArchiveOf(edit.Archive), Line = moved.Line, At = moved.At } : edit), .. staying];
        WriteLists(files, [.. edits.Where(edit => !edit.Waits)], now.ToDictionary(line => line.Key, line => line.Value.Line));
        if (edits.Count > 0)
            Write(Gta6ModsPaths.Edits, Gta6ModsEdits.TextOf(edits));
        if (replaced.Count > 0)
            Write(Gta6ModsPaths.TextureEdits, Gta6TextureEdits.TextOf(replaced));
        // (The rest is in the lists now.)
        import.Slots.RemoveAll(slot => archives.Any(pair => slot.File == Gta6ImportManifest.Normalize(pair.Name)));
        import.Save(Path.Combine(mods, Gta6ModsPaths.LegacyNew));
        foreach (var pair in archives.Where(pair => pair.Index.Pieces.Count > 0))
            Write(Rpf9Overlay.IndexNameOf(pair.Name), Rpf9Overlay.TextOf(pair.Index));
        // (A texture database that was the game's own needs nothing, but its state before the addon textures is one that is asked for.)
        foreach (var (_, file, state) in states.Where(texture => !texture.State.IsUnchanged || texture.File.StartsWith(Gta6ModsPaths.TextureBackups, StringComparison.OrdinalIgnoreCase)))
            Write(Gta6LooseFile.StateNameOf(file), Gta6LooseFile.TextOf(state));

        IEnumerable<string> names = [Rpf9Manifest.Folder, Gta6ModsPaths.Edits, Gta6ModsPaths.TextureEdits, Gta6ModsPaths.PedImport, .. archives.Select(pair => Rpf9Overlay.IndexNameOf(pair.Name)),
            .. textures.Select(texture => Gta6LooseFile.StateNameOf(texture.File)), .. archives.Select(pair => pair.Name), .. textures.Select(texture => texture.File)];
        return [.. names.Select(name => new Gta6LegacySwitch.Item(name, Gta6LegacySwitch.Exists(Path.Combine(mods, name)), Gta6LegacySwitch.Exists(Path.Combine(mods, Gta6ModsPaths.LegacyNew, name))))
            .Where(item => item.HadOld || item.HasNew)];
    }

    static string Kept(string name, long length) => length == 0 ? $"{name}: it has nothing of its own." : $"{name}: the mods' data in it ({Gta6ModsRoom.Size(length)}) is kept.";

    static string ChangedInside(string name, string what, IReadOnlyCollection<string> changed) =>
        $"{name}: {changed.Count} {what}(s) were changed inside the copy, and stay changed: {Some(changed)}.";

    static string NotInside(string name, string what, IReadOnlyCollection<string> missing) =>
        $"{name}: {missing.Count} {what}(s) that were changed before aren't in the copy, and wait to be put in again: {Some(missing)}.";

    static string Some(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(MostNames)) + (names.Count > MostNames ? ", ..." : "");

    void Write(string name, string text) => WholeFile.Write(Path.Combine(mods, Gta6ModsPaths.LegacyNew, name), text);

    static IEnumerable<IGrouping<(long From, long Length), (string Line, Rpf9PayloadRange Range)>> RangesOf(Pair pair, IEnumerable<string> lines) =>
        lines.Select(line => (Line: line, Range: Rpf9PayloadRange.Of(line)!)).Where(x => x.Range != null && pair.Starts.ContainsKey(x.Range.ArchiveId))
            .GroupBy(x => (pair.Starts[x.Range.ArchiveId] + x.Range.Offset, x.Range.Length));

    // The files that were changed inside a copy, as edits whose lines still have the data where it is there.
    IEnumerable<Gta6ModsEdit> Changed(Pair pair)
    {
        var imported = import.Slots.Where(slot => slot.File == Gta6ImportManifest.Normalize(pair.Name)).Select(slot => (From: slot.Offset, To: slot.Offset + slot.Length)).Order().ToList();
        foreach (var group in pair.Changed.GroupBy(file => file.Holder))
        {
            using var ownNested = group.Key is { } holder ? pair.Own.OpenNested(holder) : null;
            using var copyNested = group.Key is { } same ? pair.Copy.OpenNested(pair.Copy.Entries[same.Index]) : null;
            Rpf9Archive own = ownNested ?? pair.Own, copy = copyNested ?? pair.Copy;
            foreach (var (_, index, from, to) in group)
            {
                cancellation.ThrowIfCancellationRequested();
                Rpf9Entry entry = own.Entries[index], changed = copy.Entries[index];
                byte[] original = own.Extract(entry), contents = copy.Extract(changed);
                if (entry.Compression != changed.Compression)
                {
                    log.Add($"{pair.Name}: {entry.Path} was changed inside the copy, but what is there can't be read, by the game either. The game's own is used again.");
                    continue;
                }
                // (Only stored anew: what a tool that put the original back leaves.)
                if (original.AsSpan().SequenceEqual(contents))
                    continue;
                string data = Path.Combine(Gta6ModsEdits.DataFolder, $"{Guid.NewGuid():N}.bin");
                WholeFile.Write(Path.Combine(mods, data), contents);
                yield return new Gta6ModsEdit(pair.Name, group.Key == null ? [index] : [group.Key.Index, index], entry.Path, data, entry.ResourceFlags, from, own.RedirectTo(entry).ToLine(),
                    Owner: IsIn(imported, from, to) ? Gta6PedImporter.Owner : Gta6ModsEdits.LegacyOwner, Layer: Rpf9ManifestLayer.Base, Path: Gta6ModsEdits.WayTo(group.Key, entry),
                    Original: Convert.ToHexString(SHA256.HashData(original)));
            }
        }
    }

    // An edit with the way to its file, which OpenSix before 0.10 didn't note, and what the game has there: in a copy, that was
    // what the copy had.
    Gta6ModsEdit OfTheGames(Gta6ModsEdit edit) => archives.FirstOrDefault(pair => IsOf(edit, pair)) is not { } pair ? edit
        : At(pair.Own, edit.Location, (holder, archive, entry) =>
            edit with { Path = Gta6ModsEdits.WayTo(holder, entry), Original = Convert.ToHexString(SHA256.HashData(archive.Extract(entry))) }) ?? edit;

    static bool IsOf(Gta6ModsEdit edit, Pair pair) => pair.Name.Equals(edit.Archive, StringComparison.OrdinalIgnoreCase);

    // What there is to say of the file at a place in an archive, or in one that it holds; nothing when it has no such place.
    static T? At<T>(Rpf9Archive archive, int[] location, Func<Rpf9Entry?, Rpf9Archive, Rpf9Entry, T> say)
    {
        var holder = location.Length == 2 ? archive.Entries.ElementAtOrDefault(location[0]) : null;
        using var nested = holder is { IsArchive: true } ? archive.OpenNested(holder) : null;
        return location.Length == 2 && nested == null || (nested ?? archive).Entries.ElementAtOrDefault(location[^1]) is not { } entry ? default : say(holder, nested ?? archive, entry);
    }

    // The lines of the user's changes whose data isn't what the copy has in its place: an older OpenSix lists all of them anew with
    // each one that it makes in the copy, also those that were made without one or that waited.
    HashSet<string> Elsewhere(Pair pair, IEnumerable<Gta6ModsEdit> edits)
    {
        var lines = new HashSet<string>();
        // (Each is looked at without the others of its file.)
        foreach (var some in edits.Where(edit => IsOf(edit, pair) && Gta6ModsEdits.IsUsers(Gta6ModsEdits.OwnerOf(edit)) && File.Exists(Path.Combine(mods, edit.Data)))
            .GroupBy(edit => Rpf9Manifest.EntryKey(edit.Line)).SelectMany(file => file.Index()).GroupBy(x => x.Index, x => x.Item))
        {
            using var copy = Rpf9Archive.Open(Path.Combine(mods, pair.Name), keys, changes: Rpf9Changes.Of(some.Select(edit => edit.Line), Gta6ModsEdits.Owner));
            lines.UnionWith(some.Where(edit => !At(copy, edit.Location, (_, archive, entry) => Shows(archive, entry, Path.Combine(mods, edit.Data)))).Select(edit => edit.Line));
        }
        return lines;
    }

    static bool Shows(Rpf9Archive archive, Rpf9Entry entry, string data)
    {
        try
        {
            return archive.Extract(entry).AsSpan().SequenceEqual(File.ReadAllBytes(data));
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    // Gives the data that lines have in the copy places of its own. Those that have it elsewhere, and those for the game's own
    // data, stay as they are.
    void Move(Pair pair, IEnumerable<string> lines, HashSet<string> elsewhere)
    {
        var index = pair.Index;
        var views = index.Views.ToDictionary(view => view.ArchiveId);
        foreach (var data in RangesOf(pair, lines).OrderBy(data => data.Key.From))
        {
            cancellation.ThrowIfCancellationRequested();
            var (from, length) = data.Key;
            byte[]? bytes = from + length <= pair.DataEnd ? Read(pair.CopyFile, from, length) : null;
            bool isOwn = from + length <= index.BaseDataEnd && (bytes == null || Read(pair.OwnFile, from, length).AsSpan().SequenceEqual(bytes));
            foreach (var (line, range) in data)
            {
                // (An archive that is shown at a second place is read there, up to its end.)
                var view = views.GetValueOrDefault(range.ArchiveId);
                long start = view?.Place ?? pair.Starts[range.ArchiveId];
                bool isElsewhere = elsewhere.Contains(line);
                if (isOwn && !isElsewhere && (view == null || range.Offset + length <= view.Length))
                    continue;
                if (bytes != null && !isElsewhere)
                {
                    long place = Rpf9Overlay.Add(mods, index, bytes, start, Rpf9Redirect.ReachOf(Rpf9PayloadRange.RecordOf(line)));
                    pair.Moved[line] = (Rpf9PayloadRange.WithOffset(line, place - start), place);
                }
                // (What was added before the copy was put over the archive counts again without it.)
                else if (!Rpf9Overlay.Has(mods, index, start + range.Offset, length))
                    gone.Add(line);
            }
        }
    }

    // Reads all of it the way the game will.
    void Check(IEnumerable<(string Name, string File, Gta6LooseFile.State State)> states)
    {
        foreach (var pair in archives)
        {
            progress?.Report(new($"Checking {pair.Name}", Gta6LegacyCopies.Compared));
            using var seen = Rpf9Overlay.OpenRead(mods, pair.Index);
            foreach (var (line, now) in pair.Moved)
            {
                cancellation.ThrowIfCancellationRequested();
                var (was, place) = (Rpf9PayloadRange.Of(line)!, Rpf9PayloadRange.Of(now.Line)!);
                var data = new byte[was.Length];
                seen.Position = seen.PlaceOf(pair.Starts[was.ArchiveId]) + place.Offset;
                seen.ReadExactly(data);
                if (!data.AsSpan().SequenceEqual(Read(pair.CopyFile, pair.Starts[was.ArchiveId] + was.Offset, was.Length)))
                    throw NotSame(pair.Name);
            }
        }
        foreach (var (name, file, state) in states)
        {
            progress?.Report(new($"Checking {name}", Gta6LegacyCopies.Compared));
            using Stream copy = File.OpenRead(Path.Combine(mods, file)), seen = Gta6LooseFile.OpenRead(mods, state);
            if (!Gta6ImportManifest.Same(copy, seen, cancellation))
                throw NotSame(name);
        }
    }

    static InvalidDataException NotSame(string name) => new($"What was kept of {name} isn't the same as in the copy. Nothing was changed; try again.");

    // Every list by the name it has, which gives their order. What else is in the folder comes along.
    void WriteLists(IReadOnlyList<Rpf9ManifestFile> files, IReadOnlyList<Gta6ModsEdit> edits, Dictionary<string, string> moved)
    {
        string folder = Path.Combine(mods, Gta6ModsPaths.LegacyNew, Rpf9Manifest.Folder);
        IReadOnlyList<(string, Rpf9Overlay.Index)> direct = [.. Rpf9Overlay.Direct(mods), .. archives.Select(pair => (pair.Name, pair.Index))];
        IReadOnlyList<string> DataOf(IEnumerable<string> lines) => Rpf9Overlay.LinesFor(mods, lines, direct);
        void Write(string name, string owner, IEnumerable<Rpf9ManifestSection> sections)
        {
            var kept = sections.Where(section => section.Lines.Count > 0).ToList();
            if (kept.Count > 0)
                WholeFile.Write(Path.Combine(folder, name), temporary => File.WriteAllLines(temporary, Rpf9Manifest.TextOf(owner, kept, DataOf(kept.SelectMany(section => section.Lines)))));
        }
        foreach (string owner in Below)
            Write(Rpf9Manifest.FileName(Rpf9ManifestLayer.Base, owner), owner, [new(owner, [.. edits.Where(edit => Gta6ModsEdits.OwnerOf(edit) == owner).Select(edit => edit.Line)])]);
        var written = files.Where(file => Below.Contains(file.Owner)).Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(file => !written.Contains(file.Path)).ToList())
        {
            var staying = archives.Where(pair => file.Names(pair.Name)).SelectMany(pair => pair.Starts.Keys).ToHashSet();
            string? Now(string line) => staying.Count > 0 && Rpf9PayloadRange.Of(line) is { } range && staying.Contains(range.ArchiveId) ? line
                : gone.Contains(line) ? null : moved.GetValueOrDefault(line, line);
            var sections = file.Sections.Select(section => new Rpf9ManifestSection(section.Group, [.. section.Lines.Select(Now).OfType<string>()])).ToList();
            // (One that somebody wrote by hand keeps its comments when nothing in it changes.)
            if (file.Lines.SequenceEqual(sections.SelectMany(section => section.Lines)) && DataOf(file.Lines).Count == 0)
                continue;
            if (file.Lines.Count() - sections.Sum(section => section.Lines.Count) is > 0 and var lost && !Gta6ModsEdits.IsUsers(file.Owner))
                log.Add($"{Gta6ModsOwners.Describe(mods, file.Owner)}: the data of {lost} change(s) isn't in the copies any more, so they are left out. Install that again.");
            Write(Path.GetFileName(file.Path), file.Owner, sections);
            written.Add(file.Path);
        }
        string before = Rpf9Manifest.FolderOf(mods);
        foreach (string other in Directory.Exists(before) ? Directory.EnumerateFiles(before, "*", SearchOption.AllDirectories).Where(file => !written.Contains(file)) : [])
        {
            string kept = Path.Combine(folder, Path.GetRelativePath(before, other));
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            File.Copy(other, kept);
        }
    }
}
