using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A full copy in a GTA VI mods folder of one of the game's archives or texture databases, which the game reads in its place.</summary>
/// <param name="Name">The game's file, relative to the game folder.</param>
/// <param name="Files">What there is of it, relative to the mods folder: the copy, and what a texture database was before mods added to it.</param>
public sealed record Gta6LegacyCopy(string Name, IReadOnlyList<string> Files, long Length);

/// <summary>Why a <see cref="Gta6LegacyCopy"/> has to stay one.</summary>
public enum Gta6LegacyProblem
{
    None,
    /// <summary>It isn't what its name says, or a part of it is missing.</summary>
    Damaged,
    /// <summary>The game was updated since it was made, or it is from another game.</summary>
    AnotherVersion,
    /// <summary>What says where its files are was changed, so the game's own can't take its place.</summary>
    ChangedTable,
}

/// <summary>
/// OpenSix before 0.10 made full copies of the game's archives to change them ("Legacy copies", up to 77 GB each). This
/// converts a mods folder to what the mod loader reads without them (<see cref="Rpf9Overlay"/>, <see cref="Gta6LooseFile"/>):
/// each copy is compared with the game's own file, and the mods' data in it is kept together with the files that somebody
/// changed inside it (<see cref="Gta6LegacyConversion"/>). The game then reads the same as before. The copies are not deleted:
/// they wait in <see cref="Gta6ModsPaths.Legacy"/>, to go back to or to be deleted by the user (<see cref="Gta6LegacySwitch"/>).
/// </summary>
public static class Gta6LegacyCopies
{
    /// <summary>How far the work is once the copies are compared.</summary>
    internal const double Compared = 0.9;
    const int Steps = 1000;
    const string NoneWaiting = "There are no old copies to go back to.";

    /// <summary>The Legacy copies of a mods folder. What only the mods folder has isn't one.</summary>
    public static IReadOnlyList<Gta6LegacyCopy> Find(string gameFolder, string modsFolder)
    {
        string backups = Path.Combine(modsFolder, Gta6ModsPaths.TextureBackups);
        IEnumerable<(string Name, string File)> files =
        [
            .. Own(modsFolder).Select(file => Path.GetRelativePath(modsFolder, file)).Where(name => Rpf9Archive.IsArchiveName(name) || Gta6LooseFile.IsKind(name)).Select(name => (name, name)),
            // (An empty one says that there was none.)
            .. Gta6TextureBackups.Suffixes.SelectMany(suffix => (Directory.Exists(backups) ? Directory.EnumerateFiles(backups, "*" + suffix, SearchOption.AllDirectories) : [])
                .Where(file => Gta6ModsRoom.LengthOf(file) > 0).Select(file => (Path.GetRelativePath(backups, file)[..^suffix.Length], Path.GetRelativePath(modsFolder, file)))),
        ];
        return [.. files.Where(file => File.Exists(Path.Combine(gameFolder, file.Name))).GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(copy => new Gta6LegacyCopy(copy.Key, [.. copy.Select(file => file.File)], copy.Sum(file => Gta6ModsRoom.LengthOf(Path.Combine(modsFolder, file.File)))))
            .OrderByDescending(copy => copy.Length)];
    }

    // The files of a mods folder that aren't OpenSix's.
    static IEnumerable<string> Own(string modsFolder) => !Directory.Exists(modsFolder) ? []
        : Directory.EnumerateFiles(modsFolder).Concat(Directory.EnumerateDirectories(modsFolder)
            .Where(folder => !Path.GetFileName(folder).Equals(Gta6ModsPaths.Root, StringComparison.OrdinalIgnoreCase))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)));

    /// <summary>
    /// What to say when files of the game have copies now that were changed without one before: an older OpenSix knows nothing of
    /// that, and doesn't put it in. What is added to such a copy would get the places that the earlier data has. A conversion
    /// brings both together. Null when there are none.
    /// </summary>
    public static string? PutOver(string modsFolder)
    {
        string[] names = [.. Rpf9Manifest.PutOver(modsFolder), .. Gta6LooseFile.PutOver(modsFolder).Select(file => file.Name)];
        return names.Length == 0 ? null : $"{string.Join(", ", names)}: there is a full copy in the mods folder now, which an older OpenSix made or somebody put there. What was changed before without a copy "
            + "isn't in it, and may be missing or wrong in the game. Convert the mods folder, which brings both together (Tools > Legacy mods folder, or opensix gta6 mods-convert), or delete the copy. Then try again.";
    }

    /// <summary>What is seen at once of why a copy can't be converted; the rest turns up as it is compared.</summary>
    public static Gta6LegacyProblem ProblemOf(string gameFolder, string modsFolder, Gta6LegacyCopy copy)
    {
        string own = Path.Combine(gameFolder, copy.Name);
        var files = copy.Files.Select(file => Path.Combine(modsFolder, file));
        return Rpf9Archive.IsArchiveName(copy.Name) ? ProblemOf(own, files.Single())
            : !files.All(Gta6TexturePack.IsWhole) ? Gta6LegacyProblem.Damaged
            : files.All(file => Gta6TexturePack.BlocksAdded(own, file) != null) ? Gta6LegacyProblem.None : Gta6LegacyProblem.AnotherVersion;
    }

    static Gta6LegacyProblem ProblemOf(string own, string copy)
    {
        using var x = File.OpenRead(own);
        using var y = File.OpenRead(copy);
        if (y.Length < Rpf9Header.Size || !Rpf9Header.HasMagic(Read(y, 0, Rpf9Header.Size)))
            return Gta6LegacyProblem.Damaged;
        if (Rpf9Overlay.MarkOf(x) != Rpf9Overlay.MarkOf(y))
            return Gta6LegacyProblem.AnotherVersion;
        // (Mods' data goes between the game's and the trailer.)
        var header = Rpf9Header.Parse(Read(x, 0, Rpf9Header.Size));
        return y.Length < x.Length ? Gta6LegacyProblem.Damaged
            : !Read(x, 0, header.PayloadStart).AsSpan().SequenceEqual(Read(y, 0, header.PayloadStart)) ? Gta6LegacyProblem.ChangedTable
            : !Read(x, x.Length - header.TrailerSize, header.TrailerSize).AsSpan().SequenceEqual(Read(y, y.Length - header.TrailerSize, header.TrailerSize)) ? Gta6LegacyProblem.Damaged
            : Gta6LegacyProblem.None;
    }

    static byte[] Read(Stream file, long at, long length)
    {
        var data = new byte[length];
        file.Position = at;
        file.ReadExactly(data);
        return data;
    }

    /// <summary>
    /// Converts a mods folder: gives what was done, and which copies had to stay. When it fails or is cancelled the folder is as
    /// it was. The game and everything else that has the copies open has to be closed.
    /// </summary>
    public static IReadOnlyList<string> Convert(string gameFolder, string modsFolder, Rpf9Keys keys, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default) =>
        Convert(gameFolder, modsFolder, keys, Rpf9Redirect.ResourceReach, Rpf9Overlay.Room, progress, cancellation);

    /// <summary>The same with other limits, for tests with archives of a few KB.</summary>
    internal static IReadOnlyList<string> Convert(string gameFolder, string modsFolder, Rpf9Keys keys, long reach, long room, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        List<string> log = [.. Gta6ModsLayout.PrepareToRead(modsFolder), .. Gta6GameUpdate.LetGo(modsFolder)];
        var copies = Find(gameFolder, modsFolder);
        if (copies.Count == 0)
            throw new InvalidOperationException("This mods folder has no Legacy copies.");
        if (Gta6ModsArchive.Missing(modsFolder, ModsFolder.NeededLoader) is { } loader)
            throw loader;
        using var busy = Gta6LegacySwitch.Lock(modsFolder);
        if (Gta6LegacySwitch.Load(modsFolder) != null)
            throw new InvalidOperationException("The old copies of the last time are still there. Delete them, or go back to them, first.");
        string old = Path.Combine(modsFolder, Gta6ModsPaths.Legacy);
        if (Directory.Exists(old) && Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException($"There are files in {old} that OpenSix knows nothing of. Move them somewhere else first.");
        foreach (string file in copies.SelectMany(copy => copy.Files))
            NeedClosed(modsFolder, file);
        string before = Gta6LegacySwitch.Fingerprint(modsFolder);
        var over = Rpf9Manifest.PutOver(modsFolder);
        var converted = new List<Gta6LegacyCopy>();
        IReadOnlyList<Gta6LegacySwitch.Item> items;
        try
        {
            // (With it there, everything else that prepares the folder to be changed waits: Gta6LegacySwitch.Recover.)
            Directory.CreateDirectory(Path.Combine(modsFolder, Gta6ModsPaths.LegacyNew));
            using (var conversion = new Gta6LegacyConversion(gameFolder, modsFolder, keys, log, progress, cancellation))
            {
                long total = copies.Sum(copy => copy.Length), done = 0;
                foreach (var copy in copies)
                {
                    void Report(long bytes)
                    {
                        long now = Interlocked.Add(ref done, bytes);
                        if (now * Steps / total != (now - bytes) * Steps / total)
                            progress?.Report(new($"Comparing {copy.Name} with the game's own ({now * 100 / total}%)", Compared * now / total));
                    }
                    if (conversion.Add(copy, Report, reach, room))
                        converted.Add(copy);
                    else if (over.Contains(copy.Name, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"{WhyItStays(gameFolder, modsFolder, keys, copy)} It lies over what was changed before without a copy, so nothing can be converted until then.");
                    else
                        log.Add(WhyItStays(gameFolder, modsFolder, keys, copy));
                }
                if (converted.Count == 0)
                    throw new InvalidOperationException(string.Join(" ", log));
                items = conversion.Prepare();
            }
            if (Gta6LegacySwitch.Fingerprint(modsFolder) != before)
                throw new IOException("The mods folder was changed by something else meanwhile. Nothing was converted; start again.");
        }
        catch
        {
            Gta6LegacySwitch.CleanUp(modsFolder);
            throw;
        }
        progress?.Report(new("Putting everything in its place", 1) { Cancellable = false });
        Gta6LegacySwitch.Start(modsFolder, items);
        log.Add($"The old copies ({Gta6ModsRoom.Size(converted.Sum(copy => copy.Length))}) wait in {Path.Combine(modsFolder, Gta6ModsPaths.Legacy)}. Try the game, then delete them, or go back to them.");
        return log;
    }

    // (A program that only reads one keeps it from being moved, too.)
    static void NeedClosed(string modsFolder, string file)
    {
        try
        {
            File.Open(Path.Combine(modsFolder, file), FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
        }
        catch (IOException error)
        {
            throw new IOException($"{file} is open. Close the game, and whatever else has it open (another window of OpenSix, too), then try again.", error);
        }
    }

    /// <summary>What to tell the user about a copy that can't be converted.</summary>
    public static string WhyItStays(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6LegacyCopy copy)
    {
        string why = ProblemOf(gameFolder, modsFolder, copy) switch
        {
            Gta6LegacyProblem.Damaged => "it is damaged or incomplete",
            Gta6LegacyProblem.AnotherVersion => "it is from another version of the game",
            _ => "the list of its files, or of an archive in it, was changed",
        };
        var mods = ModsIn(gameFolder, modsFolder, keys, copy);
        return $"{copy.Name} stays a Legacy copy: {why}. To do without it, delete it.{(mods.Count == 0 ? "" : $" Then, before you start the game, put in again what has data in it: {string.Join(", ", mods)}.")}";
    }

    /// <summary>What has data in a copy, in words. (Not what an archive had before the copy was put over it.)</summary>
    public static IReadOnlyList<string> ModsIn(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6LegacyCopy copy)
    {
        IEnumerable<string> owners;
        if (Rpf9Archive.IsArchiveName(copy.Name))
        {
            var archives = Gta6ModsRewind.NestedStarts(Path.Combine(gameFolder, copy.Name), keys).Keys.ToHashSet();
            try
            {
                archives.UnionWith(Gta6ModsRewind.NestedStarts(Path.Combine(modsFolder, copy.Name), keys).Keys);
            }
            catch (InvalidDataException)
            {
                // It is damaged. (The game's own has the same archives in it, unless there was an update.)
            }
            owners = Rpf9Manifest.Read(modsFolder).Where(file => !file.Names(copy.Name) && file.Lines.Any(line => Rpf9PayloadRange.Of(line) is { } range && archives.Contains(range.ArchiveId)))
                .Select(file => file.Owner);
        }
        else
        {
            bool Has(string backup) => File.Exists(Path.Combine(modsFolder, Gta6ModsPaths.TextureBackup(copy.Name, backup)));
            owners = Gta6TextureEdits.Load(modsFolder).Where(edit => edit.Database.Equals(copy.Name, StringComparison.OrdinalIgnoreCase)).Select(Gta6TextureEdits.OwnerOf);
            if (Has(Gta6AddonParts.BeforeAddonsSuffix))
                owners = owners.Prepend(Gta6AddonInstaller.Owner);
            else if (Has(Gta6WeaponPictures.BeforeSuffix))
                owners = owners.Prepend(Gta6WeaponPort.MetadataOwner);
        }
        return [.. owners.Select(owner => Gta6ModsEdits.IsUsers(owner) ? "your own changes" : Gta6ModsOwners.Describe(modsFolder, owner)).Distinct()];
    }

    /// <summary>
    /// Those of a mods folder's lists that have data in Legacy copies of these archives that are gone, each with one of these:
    /// somebody deleted it, or has it somewhere else for now. The mod loader goes by such a list all the same, and the game reads
    /// whatever its own archive has there. A list names each archive without a copy that it has data in, so one that doesn't name
    /// an archive that its lines are for has data in a copy of that, unless they give the game another of the archive's own files.
    /// (<see cref="Gta6ModsEdits.Waiting"/> knows of edits, which note their archives.)
    /// </summary>
    internal static IReadOnlyList<(Rpf9ManifestFile List, string Archive)> Missing(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyList<Rpf9ManifestFile> lists, IEnumerable<string> archives)
    {
        var edited = Gta6ModsEdits.Owners(modsFolder);
        var ranges = lists.Where(list => !list.IsByHand && !edited.Contains(list.Owner))
            .SelectMany(list => list.Lines.Select(Rpf9PayloadRange.Of).OfType<Rpf9PayloadRange>().Select(range => (List: list, Range: range))).ToList();
        if (ranges.Count == 0)
            return [];
        var places = archives.AsParallel().SelectMany(name => PlacesIn(gameFolder, name, keys)).ToLookup(place => place.ArchiveId);
        var copies = places.SelectMany(place => place).Select(place => place.Name).Distinct().Where(name => File.Exists(Path.Combine(modsFolder, name))).ToHashSet();
        var missing = new List<(Rpf9ManifestFile List, string Archive)>();
        foreach (var archive in ranges.Where(x => places.Contains(x.Range.ArchiveId)
                && !places[x.Range.ArchiveId].Any(place => copies.Contains(place.Name) || x.List.Names(place.Name)))
            .Select(x => (x.List, x.Range, Place: places[x.Range.ArchiveId].First())).GroupBy(x => x.Place.Name))
        {
            using var own = Rpf9Archive.Open(Path.Combine(gameFolder, archive.Key), keys, salvage: false);
            foreach (var inside in archive.GroupBy(x => x.Place.Start))
            {
                using var nested = inside.Key == 0 ? null : own.OpenNested(own.Entries.First(entry => entry.Offset == inside.Key));
                var files = (nested ?? own).Entries.Select(entry => entry.StoredAt).ToHashSet();
                missing.AddRange(inside.Where(x => !files.Contains(x.Range.Offset)).Select(x => (x.List, archive.Key)));
            }
        }
        return [.. missing.DistinctBy(x => x.List.Path)];
    }

    // Where the archives of a file start in it. (Nothing is known of what is in one that can't be read.)
    static IEnumerable<(ulong ArchiveId, string Name, long Start)> PlacesIn(string gameFolder, string name, Rpf9Keys keys)
    {
        try
        {
            return Gta6ModsRewind.NestedStarts(Path.Combine(gameFolder, name), keys).Select(archive => (archive.Key, name, archive.Value));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The old copies that wait since a mods folder was converted, with their sizes; none once they are deleted.</summary>
    public static IReadOnlyList<(string Name, long Length)> Waiting(string modsFolder) => Gta6LegacySwitch.Load(modsFolder) is { IsDone: true } record
        ? [.. Gta6LegacySwitch.OldCopies(modsFolder, record).Select(copy => (copy.Name, Gta6ModsRoom.LengthOf(copy.Path)))] : [];

    /// <summary>
    /// Puts a converted mods folder back to what it was. Only while nothing was installed, removed or changed since, and the game
    /// is the same: the old copies know nothing of that.
    /// </summary>
    public static void GoBack(string gameFolder, string modsFolder)
    {
        Gta6ModsLayout.PrepareToRead(modsFolder);
        if (Waiting(modsFolder).Count == 0)
            throw new InvalidOperationException(NoneWaiting);
        using var busy = Gta6LegacySwitch.Lock(modsFolder);
        var record = Gta6LegacySwitch.Load(modsFolder) ?? throw new InvalidOperationException(NoneWaiting);
        if (!Gta6LegacySwitch.IsWhole(modsFolder, record))
            throw new InvalidOperationException("Some of the old copies are gone, so there is no going back to them.");
        if (Gta6LegacySwitch.Fingerprint(modsFolder) != record.After)
            throw new InvalidOperationException("Mods were installed or removed, or files changed, since the mods folder was converted. The old copies know nothing of that, so there is no going back to them.");
        if (Gta6LegacySwitch.InTheWay(modsFolder, record) is { } taken)
            throw new InvalidOperationException($"There is a new {taken} in the mods folder, which was put there after it was converted. Move it somewhere else first, then go back to the old copies.");
        // (They lie there as they did in the mods folder.)
        string old = Path.Combine(modsFolder, Gta6ModsPaths.Legacy);
        foreach (var (copy, problem) in Find(gameFolder, old).Select(copy => (copy, ProblemOf(gameFolder, old, copy))).Where(x => x.Item2 != Gta6LegacyProblem.None))
            throw new InvalidOperationException(problem == Gta6LegacyProblem.Damaged ? $"The old copy of {copy.Name} is damaged, so there is no going back to the old copies."
                : $"The game's own {copy.Name} has changed since the mods folder was converted (a game update?), so there is no going back to the old copies.");
        Gta6LegacySwitch.GoBack(modsFolder, record);
    }

    /// <summary>Deletes the old copies that wait since a mods folder was converted. There is no going back then.</summary>
    public static void DeleteOld(string modsFolder)
    {
        Gta6ModsLayout.PrepareToRead(modsFolder);
        if (Waiting(modsFolder).Count == 0)
            return;
        using var busy = Gta6LegacySwitch.Lock(modsFolder);
        if (Gta6LegacySwitch.Load(modsFolder) is { } record)
            Gta6LegacySwitch.Forget(modsFolder, record);
    }
}
