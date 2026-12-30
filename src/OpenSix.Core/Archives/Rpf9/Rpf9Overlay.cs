using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Archives of a GTA VI mods folder that have no copy there. The game reads its own archive, and the larp plugin lays the
/// mods' data between that archive's data and its trailer as it is read (plugins/larp/larp_overlay_files.cpp), straight from
/// the files the data lies in: a mod package's <see cref="PackageFolder"/> folder, or a file of its own in
/// <see cref="PieceFolder"/>. Such an archive goes by the path its copy would have (<c>mods\anim.rpf</c>), so installers use
/// it as they do a copy: <see cref="OpenRead"/> gives the archive as the game sees it, <see cref="Append"/> adds to it, and
/// <see cref="LinesFor"/> gives the manifest lines the plugin finds the data by. Data keeps its place for as long as it is
/// used, and the same data added again gets the place it has.
/// </summary>
public static class Rpf9Overlay
{
    public const string IndexFolder = @"opensix\state\direct", PieceFolder = @"opensix\pieces", PackageFolder = "ready/";
    const string OwnFolder = "opensix", RecordFolder = @"\opensix\state\", TheArchiveItself = "-";
    // Room: for the mods' data that every archive reaches, those lying too far away by their second views.
    internal const long Room = 1L << 33;
    const long Page = 0x1000, MostMoved = 1L << 30;
    const int MostFiles = 60000, Marked = 0x1B0;

    /// <param name="Place">Where the data is in the archive as the game sees it.</param>
    /// <param name="File">The file it lies in, relative to <c>mods\opensix</c>.</param>
    /// <param name="Offset">Where it starts in that file.</param>
    internal sealed record Piece(long Place, long Length, string File, long Offset, string Sha256);

    /// <summary>
    /// An archive stored in the game's, which the game is shown a second time after the <see cref="Room"/> for mods' data: that
    /// data is out of its resources' reach from where the archive lies (265 of the 2,050 in levels.rpf). Its place is settled
    /// before the first data is added and never changes.
    /// </summary>
    /// <param name="Start">Where it lies in the game's archive.</param>
    /// <param name="Line">The redirect that has the game read it at <paramref name="Place"/>.</param>
    internal sealed record View(ulong ArchiveId, long Start, long Length, long Place, string Line);

    /// <param name="Base">The game's own archive, with its size and its mark (<see cref="MarkOf"/>) when the first data was added.</param>
    internal sealed record Index(string Base, long BaseSize, string Mark, long BaseDataEnd, List<View> Views, List<Piece> Pieces);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly Lock writing = new();

    /// <summary>Whether a path in a mods folder stands for one of the game's archives read together with the mods' data.</summary>
    public static bool IsDirect(string path) => Locate(path) != null;

    /// <summary>Whether a mods folder has an archive, as a copy or as a direct one.</summary>
    public static bool Exists(string path) => File.Exists(path) || IsDirect(path);

    // The mods folder and the index file of a direct archive. A copy that is there is what the game reads.
    static (string Mods, string IndexFile)? Locate(string path)
    {
        if (!Rpf9Archive.IsArchiveName(path) || File.Exists(path))
            return null;
        string full = Path.GetFullPath(path);
        for (string? mods = Path.GetDirectoryName(full); mods != null; mods = Path.GetDirectoryName(mods))
            if (IndexFile(mods, Path.GetRelativePath(mods, full)) is var file && File.Exists(file))
                return (mods, file);
        return null;
    }

    static string IndexFile(string mods, string archive) => Path.Combine(mods, IndexNameOf(archive));

    /// <summary>The file, relative to the mods folder, that says what an archive without a copy has.</summary>
    internal static string IndexNameOf(string archive) => Path.Combine(IndexFolder, archive + ".json");

    static Index Load(string indexFile)
    {
        var index = JsonSerializer.Deserialize<Index>(File.ReadAllText(indexFile), Json) ?? throw new InvalidDataException($"{indexFile} is empty.");
        return index with { Base = GameFile(indexFile, index.Base) };
    }

    /// <summary>
    /// The game's own file that a record in a mods folder names. When the game folder was moved, with the mods folder in it,
    /// the file is in the one that is there now.
    /// </summary>
    internal static string GameFile(string record, string named)
    {
        string game = Path.GetDirectoryName(record[..record.LastIndexOf(RecordFolder, StringComparison.OrdinalIgnoreCase)])!;
        if (named.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return named;
        string[] parts = named.Split(Path.DirectorySeparatorChar);
        return Enumerable.Range(1, parts.Length - 1).Select(from => Path.Combine([game, .. parts[from..]])).FirstOrDefault(File.Exists) ?? named;
    }

    static void Save(string indexFile, Index index) => WholeFile.Write(indexFile, TextOf(index));

    internal static string TextOf(Index index) => JsonSerializer.Serialize(index, Json);

    /// <summary>The mods folder's archives without a copy, by the paths their copies would have.</summary>
    public static IReadOnlyList<string> Archives(string mods) => [.. Names(mods).Select(archive => Path.Combine(mods, archive)).Where(IsDirect)];

    // The archives that mods' data was added to without a copy, by their names in the mods folder.
    static IEnumerable<string> Names(string mods)
    {
        string folder = Path.Combine(mods, IndexFolder);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file)[..^".json".Length]).Order(StringComparer.OrdinalIgnoreCase)
            : [];
    }

    /// <summary>Those of them that have a copy now, which an older OpenSix made or somebody put there, and whether that lies over data.</summary>
    internal static IEnumerable<(string Name, bool HasData)> PutOver(string mods) =>
        Names(mods).Where(archive => File.Exists(Path.Combine(mods, archive))).Select(archive => (archive, Load(IndexFile(mods, archive)).Pieces.Count > 0));

    /// <summary>The archives without a copy by their names in the mods folder, with what they have.</summary>
    /// <param name="named">Archives that count as such although a copy was put over them since.</param>
    internal static IReadOnlyList<(string Archive, Index Index)> Direct(string mods, IReadOnlyCollection<string>? named = null) =>
        [.. Names(mods).Where(archive => !File.Exists(Path.Combine(mods, archive)) || named?.Contains(archive, StringComparer.OrdinalIgnoreCase) == true)
            .Select(archive => (archive, Load(IndexFile(mods, archive))))];

    /// <summary>
    /// What an archive that has a Legacy copy is to have once that is gone, for data to be added (<see cref="Add"/>): nothing
    /// yet, or what mods added to it before the copy was put over it.
    /// </summary>
    internal static Index Beside(string mods, string archive, string gameArchive, Rpf9Keys keys, long reach, long room) =>
        IndexFile(mods, archive) is var file && File.Exists(file) && Load(file) is var earlier && !IsOutdated(earlier) ? earlier : IndexOf(gameArchive, keys, reach, room);

    /// <summary>Has mods add to one of the game's archives without a copy of it; gives the path that stands for it.</summary>
    public static string Begin(string mods, string archive, string gameArchive, Rpf9Keys keys) => Begin(mods, archive, gameArchive, keys, Rpf9Redirect.ResourceReach, Room);

    /// <summary>The same with other limits, for tests with archives of a few KB.</summary>
    internal static string Begin(string mods, string archive, string gameArchive, Rpf9Keys keys, long reach, long room)
    {
        string path = Path.Combine(mods, archive);
        lock (writing)
            if (!File.Exists(path) && (Locate(path) is not var (_, file) || !IsCurrent(path, Load(file))))
                Save(IndexFile(mods, archive), IndexOf(gameArchive, keys, reach, room));
        return path;
    }

    static Index IndexOf(string gameArchive, Rpf9Keys keys, long reach, long room)
    {
        using var file = File.OpenRead(gameArchive);
        var index = new Index(Path.GetFullPath(gameArchive), file.Length, MarkOf(file), DataEndOf(file), [], []);
        long roomEnd = NextPage(index.BaseDataEnd) + room, place = roomEnd;
        if (roomEnd <= reach)
            return index;
        using var archive = Rpf9Archive.Open(gameArchive, keys);
        byte[]? table = null;
        foreach (var entry in archive.Entries.Where(entry => entry is { IsArchive: true, Compression: Rpf9Compression.None, IsEncrypted: false }
            && entry.Offset + reach < roomEnd))
        {
            byte[] record = (table ??= archive.DecryptedTable()).AsSpan(entry.RecordAt, Rpf9Archive.RecordSize).ToArray();
            Rpf9Redirect.SetOffset(record, place);
            index.Views.Add(new View(Rpf9Header.Parse(archive.ReadStored(entry.Offset, Rpf9Header.Size)).ArchiveId, entry.Offset, entry.StoredSize, place,
                new Rpf9Redirect(archive.Header.ArchiveId, entry.RecordAt, -1, record, 0, []).ToLine()));
            place = NextPage(place + entry.StoredSize);
        }
        return index;
    }

    static long DataEndOf(Stream archive)
    {
        var head = new byte[Rpf9Header.Size];
        archive.Position = 0;
        archive.ReadExactly(head);
        return archive.Length - Rpf9Header.Parse(head).TrailerSize;
    }

    /// <summary>
    /// Tells a version of an archive from the others: FNV-1a of its header and the signed start of its table. The larp plugin
    /// checks it by the same rule (kMarked in larp_overlay_files.cpp).
    /// </summary>
    internal static string MarkOf(Stream archive) => MarkOf(archive, Marked);

    /// <summary>The hash of a file's first bytes, as the plugin makes it.</summary>
    internal static string MarkOf(Stream file, int length)
    {
        var head = new byte[length];
        file.Position = 0;
        file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        ulong hash = 0xCBF29CE484222325;
        foreach (byte value in head)
            hash = (hash ^ value) * 0x100000001B3;
        return hash.ToString("X", CultureInfo.InvariantCulture);
    }

    /// <summary>The game's own archive a direct one is read from: its table and its own entries are the same.</summary>
    internal static string DiskPath(string path) => Locate(path) is var (_, file) ? Load(file).Base : path;

    /// <summary>Opens an archive of a mods folder (or any other file) as the game sees it.</summary>
    public static Stream OpenRead(string path)
    {
        if (Locate(path) is not var (mods, file))
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return OpenRead(mods, Load(file));
    }

    internal static Rpf9OverlayStream OpenRead(string mods, Index index)
    {
        var archive = File.Open(index.Base, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // (Nothing of the mods is in it then, but where it all lies stays known until it is let go of.)
        bool isOutdated = IsOutdated(index, archive);
        return new Rpf9OverlayStream(archive, Path.Combine(mods, OwnFolder), isOutdated ? index with { BaseDataEnd = DataEndOf(archive), Views = [] } : index) { IsOutdated = isOutdated };
    }

    static bool IsOutdated(Index index, Stream archive) => index.BaseSize != archive.Length || index.Mark != MarkOf(archive);

    static bool IsOutdated(Index index)
    {
        if (!File.Exists(index.Base))
            return true;
        using var archive = File.OpenRead(index.Base);
        return IsOutdated(index, archive);
    }

    /// <summary>Whether mods' data was added to a direct archive when the game had another version of it, or still had it.</summary>
    internal static bool IsOutdated(string path) => Locate(path) is var (_, file) && Load(file) is { Pieces.Count: > 0 } index && IsOutdated(index);

    /// <summary>Whether an archive can be read: the game may no longer have the one that a direct one is made of.</summary>
    public static bool IsReadable(string path) => File.Exists(DiskPath(path));

    /// <summary>The archives of a mods folder that this goes for, by their names in it; also those that a copy was put over since.</summary>
    internal static IReadOnlySet<string> Outdated(string mods) =>
        Names(mods).Where(archive => Load(IndexFile(mods, archive)) is { Pieces.Count: > 0 } index && IsOutdated(index)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The length of an archive as the game sees it.</summary>
    public static long LengthOf(string path)
    {
        using var file = OpenRead(path);
        return file.Length;
    }

    /// <summary>
    /// Adds data to a direct archive and gives its place, less than <paramref name="reach"/> after <paramref name="start"/>:
    /// where the archive in it starts that the data is for.
    /// </summary>
    internal static long Append(string path, ReadOnlySpan<byte> data, long start, long reach)
    {
        lock (writing)
        {
            var (mods, file) = Locate(path) ?? throw new FileNotFoundException($"{path} is not in the mods folder.", path);
            var index = Load(file);
            if (!IsCurrent(path, index))
                throw new InvalidOperationException($"{path} stands for another version of the game's archive.");
            int before = index.Pieces.Count;
            long place = Add(mods, index, data, start, reach);
            if (index.Pieces.Count > before)
                Save(file, index);
            return place;
        }
    }

    /// <summary>The same for an archive's index that isn't saved yet.</summary>
    internal static long Add(string mods, Index index, ReadOnlySpan<byte> data, long start, long reach)
    {
        if (index.Views.Any(view => view.Start == start))
            throw new ArgumentException($"The archive at 0x{start:X} of {index.Base} is read at its second place, not there.", nameof(start));
        var padded = new byte[(data.Length + 15) & ~15];
        data.CopyTo(padded);
        string hash = Convert.ToHexString(SHA256.HashData(padded));
        if (index.Pieces.FirstOrDefault(piece => piece.Sha256 == hash && piece.Length == padded.Length && piece.Place >= start && piece.Place - start < reach
            && IsThere(mods, piece)) is { } same)
            return same.Place;
        long place = FreePlace(index, padded.Length, start);
        if (place - start >= reach)
            throw new InvalidOperationException($"Mods fill the room in {Path.GetFileName(index.Base)} that all of its files reach. Uninstall mods that add to it first.");
        string own = Path.Combine(PieceFolder, hash + ".bin");
        WritePiece(Path.Combine(mods, own), padded);
        index.Pieces.Add(new Piece(place, padded.Length, Path.GetRelativePath(OwnFolder, own), 0, hash));
        return place;
    }

    static void WritePiece(string file, byte[] data)
    {
        if (!IsWritten(file, data.Length))
            WholeFile.Write(file, data);
    }

    /// <summary>
    /// Whether the file that is named after some of mods' data has it already. It isn't written again then: the running game
    /// has what it read at its start open for as long as it runs, and a file it no longer needs stays until it has ended.
    /// </summary>
    internal static bool IsWritten(string file, long length)
    {
        if (new FileInfo(file) is not { Exists: true } there || there.Length != length)
            return false;
        using var data = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(data)) == Path.GetFileNameWithoutExtension(file);
    }

    /// <summary>Whether mods' data that is there lies at <paramref name="place"/>.</summary>
    internal static bool Has(string mods, Index index, long place, long length) =>
        index.Pieces.Any(piece => piece.Place == place && piece.Length >= length && IsThere(mods, piece));

    // Mods' data and lines are made for one version of the game's archive: a changed one is added to once all of it is out.
    static bool IsCurrent(string path, Index index) => !IsOutdated(index) || (index.Pieces.Count == 0 ? false
        : throw new InvalidDataException($"The game's {Path.GetFileName(path)} has changed since mods were installed (a game update?): uninstall all mods that add to it, then install them again."));

    static bool IsThere(string mods, Piece piece) =>
        new FileInfo(Path.Combine(mods, OwnFolder, piece.File)) is { Exists: true } file && file.Length >= piece.Offset + piece.Length;

    // The first gap that is long enough, after the game's own data and the start of the archive the data is for: a resource's
    // record reaches 64 GB from there, so the places must not creep away.
    static long FreePlace(Index index, long length, long start)
    {
        long place = NextPage(Math.Max(index.BaseDataEnd, start));
        foreach (var (from, to) in index.Pieces.Select(piece => (piece.Place, piece.Place + piece.Length))
            .Concat(index.Views.Select(view => (view.Place, view.Place + view.Length))).Where(taken => taken.Item2 > place).Order())
        {
            if (from - place >= length)
                break;
            place = Math.Max(place, NextPage(to));
        }
        return place;
    }

    static long NextPage(long at) => (at + Page - 1) & ~(Page - 1);

    /// <summary>Notes what a direct archive has now; the result puts it back.</summary>
    internal static Action? Snapshot(string path)
    {
        if (Locate(path) is not var (_, file))
            return null;
        byte[] before = File.ReadAllBytes(file);
        return () => File.WriteAllBytes(file, before);
    }

    /// <summary>
    /// The lines the plugin finds the data of these manifest lines by: the version of each archive, each file with its size (a
    /// changed one is not read), each piece, and each archive that the game is to read at its second place. None for lines
    /// whose data is in an archive copy or the game's own.
    /// </summary>
    /// <param name="direct">The archives without a copy, when not those that have none now (<see cref="Direct"/>).</param>
    internal static IReadOnlyList<string> LinesFor(string mods, IEnumerable<string> lines, IReadOnlyList<(string Archive, Index Index)>? direct = null)
    {
        var used = Used(lines, direct ?? Direct(mods)).Where(x => x.Pieces.Count > 0).ToList();
        string Line(FormattableString line) => line.ToString(CultureInfo.InvariantCulture);
        return
        [
            .. used.Select(x => Line($"archive {Slashes(x.Archive)} {x.Index.BaseSize:X} {x.Index.Mark}")),
            .. used.SelectMany(x => x.Pieces).Select(piece => piece.File).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Line($"source {Slashes(file)} {new FileInfo(Path.Combine(mods, OwnFolder, file)).Length:X}")),
            .. used.SelectMany(x => x.Pieces.Select(piece => (piece.Place, piece.Length, File: Slashes(piece.File), piece.Offset))
                    .Concat(x.Views.Select(view => (view.Place, view.Length, File: TheArchiveItself, Offset: view.Start))).OrderBy(data => data.Place)
                .Select(data => Line($"data {Slashes(x.Archive)} {data.Place:X} {data.Length:X} {data.File} {data.Offset:X}"))),
            .. used.SelectMany(x => x.Views.Select(view => view.Line)),
        ];
    }

    static string Slashes(string path) => path.Replace('\\', '/');

    // What these lines use of each direct archive: the mods' data, and the archives that are read at their second places.
    static List<(string Archive, Index Index, HashSet<Piece> Pieces, List<View> Views)> Used(IEnumerable<string> lines, IReadOnlyList<(string Archive, Index Index)> direct)
    {
        var used = new List<(string, Index, HashSet<Piece>, List<View>)>();
        if (direct.Count == 0)
            return used;
        var ranges = lines.Select(Rpf9PayloadRange.Of).OfType<Rpf9PayloadRange>().Distinct().GroupBy(range => range.ArchiveId).ToList();
        foreach (var (name, index) in direct)
        {
            if (!File.Exists(index.Base))
            {
                used.Add((name, index, [], []));
                continue;
            }
            var pieces = new HashSet<Piece>();
            var views = new List<View>();
            var byPlace = index.Pieces.ToDictionary(piece => piece.Place);
            var byLength = index.Pieces.ToLookup(piece => piece.Length);
            var far = index.Views.ToDictionary(view => view.ArchiveId);
            using var archive = File.OpenRead(index.Base);
            bool isOutdated = IsOutdated(index, archive);
            foreach (var group in ranges)
            {
                var view = far.GetValueOrDefault(group.Key);
                long? start = view?.Place ?? group.SelectMany(range => byLength[range.Length].Select(piece => piece.Place - range.Offset)).Distinct()
                    .Where(start => StartsAt(archive, start, group.Key)).Select(start => (long?)start).FirstOrDefault();
                if (start is not long nested)
                    continue;
                // (The rest points at the archive's own data.)
                var added = group.Where(range => view == null ? nested + range.Offset >= index.BaseDataEnd : range.Offset >= view.Length).ToList();
                foreach (var range in added)
                    if (byPlace.TryGetValue(nested + range.Offset, out var piece) && piece.Length >= range.Length)
                        pieces.Add(piece);
                    else if (!isOutdated)
                        throw new InvalidDataException($"{Path.GetFileName(name)} has no mods' data at 0x{nested + range.Offset:X}.");
                if (view != null && added.Count > 0)
                    views.Add(view);
            }
            used.Add((name, index, pieces, views));
        }
        return used;
    }

    static bool StartsAt(FileStream archive, long start, ulong archiveId)
    {
        if (start < 0 || start + Rpf9Header.Size > archive.Length)
            return false;
        var head = new byte[Rpf9Header.Size];
        archive.Position = start;
        archive.ReadExactly(head);
        return Rpf9Header.HasMagic(head) && Rpf9Header.Parse(head).ArchiveId == archiveId;
    }

    /// <summary>Lets go of the data no manifest line uses any more, and of what was in archives that the game no longer has.</summary>
    public static void Collect(string mods)
    {
        lock (writing)
        {
            // (What was made for another version of an archive is of no use any more, with a copy put over that or without.)
            foreach (var (archive, index, pieces, _) in Used(Rpf9Manifest.AllLines(mods), Direct(mods, Outdated(mods))))
                if (!File.Exists(index.Base))
                    File.Delete(IndexFile(mods, archive));
                else if (pieces.Count < index.Pieces.Count)
                    Save(IndexFile(mods, archive), index with { Pieces = [.. index.Pieces.Where(pieces.Contains)] });
            DeleteUnusedFiles(mods);
        }
    }

    // (Also what an archive has that a copy was put over: the game reads it again once that is gone.)
    static void DeleteUnusedFiles(string mods)
    {
        string folder = Path.Combine(mods, IndexFolder);
        var used = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).SelectMany(file => Load(file).Pieces) : [];
        DeleteOthers(Path.Combine(mods, PieceFolder), used.Select(piece => Path.GetFileName(piece.File)));
    }

    /// <summary>Deletes the files of a folder of mods' data that aren't <paramref name="used"/>. Those that the running game still reads stay until the next time.</summary>
    internal static void DeleteOthers(string folder, IEnumerable<string?> used)
    {
        var names = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(file => !names.Contains(Path.GetFileName(file))) : [])
            try
            {
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
    }

    /// <summary>The files of its own that mods' data lies in now, for <see cref="MoveInto"/> to leave alone later.</summary>
    internal static IReadOnlySet<string> OwnFiles(string mods) => Directory.Exists(Path.Combine(mods, PieceFolder))
        ? Directory.EnumerateFiles(Path.Combine(mods, PieceFolder)).Select(file => Path.GetFileName(file)).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>();

    /// <summary>
    /// Moves the data that lies in files of its own into a mod package, which the game then reads it from. The package's
    /// other files stay as they are. Data that can't be moved stays where it is, which works as well.
    /// </summary>
    /// <param name="package">The package, relative to the mods folder.</param>
    /// <param name="staying">The files that aren't the package's: what was there before it was installed (<see cref="OwnFiles"/>).</param>
    public static void MoveInto(string mods, string package, IReadOnlySet<string> staying)
    {
        lock (writing)
        {
            string own = Path.GetRelativePath(OwnFolder, PieceFolder), target = Path.Combine(mods, package), inOwn = Path.GetRelativePath(OwnFolder, package);
            var indexes = Archives(mods).Select(path => Locate(path)!.Value.IndexFile).Select(file => (File: file, Index: Load(file))).ToList();
            var all = indexes.SelectMany(x => x.Index.Pieces).ToList();
            bool IsNew(Piece piece) => string.Equals(Path.GetDirectoryName(piece.File), own, StringComparison.OrdinalIgnoreCase) && !staying.Contains(Path.GetFileName(piece.File));
            var moving = all.Where(piece => IsNew(piece) || string.Equals(piece.File, inOwn, StringComparison.OrdinalIgnoreCase)).DistinctBy(piece => piece.Sha256).ToList();
            if (!moving.Any(IsNew) || !Fits(target, moving))
                return;
            string temporary = target + ".tmp";
            Dictionary<string, long> places;
            try
            {
                WritePackage(target, temporary, moving, piece => ReadPiece(mods, piece));
                places = Places(temporary);
                WholeFile.MoveOver(temporary, target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // (Something else has the package open, or the disk is full.)
                File.Delete(temporary);
                return;
            }
            var moved = moving.ToDictionary(piece => piece.Sha256, piece => places[PackageFolder + piece.Sha256 + ".bin"]);
            Repoint(mods, indexes, piece => moved.TryGetValue(piece.Sha256, out long offset) && !staying.Contains(Path.GetFileName(piece.File)) ? piece with { File = inOwn, Offset = offset } : piece);
        }
    }

    /// <summary>Takes the data still in use out of a mod package that is about to go.</summary>
    /// <param name="package">The package, relative to the mods folder.</param>
    public static void MoveOutOf(string mods, string package)
    {
        Collect(mods);
        lock (writing)
        {
            string inOwn = Path.GetRelativePath(OwnFolder, package);
            var indexes = Archives(mods).Select(path => Locate(path)!.Value.IndexFile).Select(file => (File: file, Index: Load(file))).ToList();
            var leaving = indexes.SelectMany(x => x.Index.Pieces).Where(piece => string.Equals(piece.File, inOwn, StringComparison.OrdinalIgnoreCase)).ToList();
            if (leaving.Count == 0)
                return;
            foreach (var piece in leaving.DistinctBy(piece => piece.Sha256))
                WritePiece(Path.Combine(mods, PieceFolder, piece.Sha256 + ".bin"), ReadPiece(mods, piece));
            Repoint(mods, indexes, piece => string.Equals(piece.File, inOwn, StringComparison.OrdinalIgnoreCase)
                ? piece with { File = Path.Combine(Path.GetRelativePath(OwnFolder, PieceFolder), piece.Sha256 + ".bin"), Offset = 0 } : piece);
        }
    }

    // The files the data was in go last: until the manifests name the new ones, the game still finds it there.
    static void Repoint(string mods, List<(string File, Index Index)> indexes, Func<Piece, Piece> now)
    {
        foreach (var (file, index) in indexes)
            Save(file, index with { Pieces = [.. index.Pieces.Select(now)] });
        Rpf9Manifest.RefreshData(mods);
        DeleteUnusedFiles(mods);
    }

    static byte[] ReadPiece(string mods, Piece piece)
    {
        using var file = File.Open(Path.Combine(mods, OwnFolder, piece.File), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[piece.Length];
        file.Position = piece.Offset;
        file.ReadExactly(data);
        return data;
    }

    // The package must stay one that opens, and its new files are held in memory while it is written.
    static bool Fits(string package, List<Piece> pieces)
    {
        using var zip = ZipFile.OpenRead(package);
        long added = pieces.Sum(piece => piece.Length);
        return added <= MostMoved && zip.Entries.Sum(entry => entry.Length) + added <= ZipSafety.MaxTotalSize && zip.Entries.Count + pieces.Count < MostFiles;
    }

    // The files as they are stored, not compressed again, but for earlier data of this kind.
    static void WritePackage(string source, string target, List<Piece> pieces, Func<Piece, byte[]> read)
    {
        File.Copy(source, target, overwrite: true);
        using var zip = ZipFile.Open(target, ZipArchiveMode.Update);
        foreach (var old in zip.Entries.Where(entry => entry.FullName.StartsWith(PackageFolder, StringComparison.OrdinalIgnoreCase)).ToList())
            old.Delete();
        foreach (var piece in pieces)
            using (var output = zip.CreateEntry(PackageFolder + piece.Sha256 + ".bin", CompressionLevel.NoCompression).Open())
                output.Write(read(piece));
    }

    // Where the files under PackageFolder start in the zip.
    static Dictionary<string, long> Places(string package)
    {
        using var file = File.OpenRead(package);
        return ZipSafety.StoredFiles(file, PackageFolder);
    }

    /// <summary>
    /// Makes a real copy of a direct archive, with the mods' data at the places it has: for whoever wants one. The game reads
    /// the copy from then on.
    /// </summary>
    public static void WriteCopy(string path, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        lock (writing)
        {
            var (mods, file) = Locate(path) ?? throw new FileNotFoundException($"{path} is not in the mods folder.", path);
            if (Used(Rpf9Manifest.AllLines(mods), Direct(mods)).Any(x => x.Views.Count > 0 && string.Equals(Path.Combine(mods, x.Archive), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
                throw new NotSupportedException($"Files are changed in {Path.GetFileName(path)} that a copy of it can't hold: their archives start more than 64 GB before the new data. Restore them, or uninstall the mods that changed them, first.");
            WholeFile.Write(path, temporary =>
            {
                using var input = OpenRead(mods, Load(file) with { Views = [] });
                using var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[4 << 20];
                for (int read; (read = input.Read(buffer)) > 0; progress?.Report((double)input.Position / input.Length))
                {
                    cancellation.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                }
            });
            File.Delete(file);
            Rpf9Manifest.RefreshData(mods);
            DeleteUnusedFiles(mods);
        }
    }

    /// <summary>What is wrong with a direct archive's data: files that are missing or no longer what was installed.</summary>
    public static IReadOnlyList<string> Problems(string path)
    {
        if (Locate(path) is not var (mods, file))
            return [];
        var index = Load(file);
        if (index.Pieces.Count > 0 && IsOutdated(index))
            return [$"{Path.GetFileName(path)}: the game has another version of it than what is changed in it was made for (a game update?), so nothing of that is in the game."];
        return [.. index.Pieces.Where(piece => !IsThere(mods, piece) || Convert.ToHexString(SHA256.HashData(ReadPiece(mods, piece))) != piece.Sha256)
            .Select(piece => $"{Path.GetFileName(path)}: the mods' data at 0x{piece.Place:X} is missing or changed in {piece.File}.")];
    }
}
