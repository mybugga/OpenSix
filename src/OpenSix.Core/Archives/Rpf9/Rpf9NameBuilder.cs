using System.Collections.Concurrent;
using System.Text;

namespace OpenSix.Core.Archives.Rpf9;

public enum Rpf9NameStage
{
    /// <summary>Reading the archive tables and the strings in the game's files.</summary>
    Reading,
    /// <summary>Hashing candidate paths made from those strings.</summary>
    Matching,
}

public readonly record struct Rpf9NameProgress(Rpf9NameStage Stage, double Fraction, int Named, int Total);

/// <summary>
/// Finds the paths behind the hashes in a GTA VI install's archive tables from the install itself: every string that
/// could be a path is taken from the executable, the loose files and the archive entries (text, meta and other small
/// files), then tried as written, from each of its folders down (nested archives hash paths from their own root),
/// without its extension, in the folders already found in the same archive, and with its numbers counted through
/// (map tiles and numbered parts). Hashes are 64-bit, so a match is the real path.
/// </summary>
public sealed class Rpf9NameBuilder
{
    /// <summary>Entries up to this size are searched for strings (meta, text, UI and other small files).</summary>
    internal const int StringSourceLimit = 4 * 1024 * 1024;
    internal const int MaxStringLength = 260;
    internal const int MaxSegmentLength = 96;
    /// <summary>Caps the folder-and-name combinations hashed per archive and round, which keeps a build to minutes.</summary>
    const long CombinationBudget = 400_000_000;
    const int ExpansionRounds = 4;

    // Content types whose entries are searched for strings, and those never worth reading (audio, video, archives).
    internal static readonly HashSet<string> TextTypes = ["xml", "txt"];
    internal static readonly HashSet<string> StringTypes = ["psin", "rbf", "bin", "gfx"];
    /// <summary>
    /// Resource types whose system section names other entries (models and their parts, clips, cutscene and particle
    /// assets), by resource kind: zdr, zft, zdd, ztd, zcd, zpmd, zpm, zpt, zad, zas, zmmd and zldbmt. Sampled, these held
    /// 0.1 to 2.3 strings per resource that are themselves unresolved entry names; the others (zmap, zbn, zmt, znv and
    /// most GTA VI-only types) held none.
    /// </summary>
    internal static readonly HashSet<uint> NamingResourceKinds = [2, 3, 4, 5, 67, 69, 70, 72, 78, 87, 102, 111];
    internal const int ResourceStringLimit = 1024 * 1024;
    static readonly string[] LooseTextExtensions = [".xml", ".config", ".txt", ".meta", ".json"];

    /// <summary>
    /// The real extensions tried for each recognized content type, besides none (the usual case in GTA VI), and those
    /// learned from the paths found.
    /// </summary>
    internal static readonly Dictionary<string, string[]> TypeExtensions = new()
    {
        ["xml"] = ["xml", "meta", "ymt", "dat"],
        ["txt"] = ["txt", "dat", "csv", "ini", "meta"],
        ["bk2"] = ["bk2"],
        ["awc"] = ["awc"],
        ["dds"] = ["dds"],
        ["png"] = ["png"],
        ["gfx"] = ["gfx"],
        ["bin"] = ["dat", "bin", "meta"],
    };

    sealed class Scope(string label, ulong? archiveHash)
    {
        public string Label { get; } = label;
        /// <summary>The path hash of a nested archive, whose path names the map area it holds (see <see cref="TryArchiveSections"/>).</summary>
        public ulong? ArchiveHash { get; } = archiveHash;
        public List<ulong> Hashes { get; } = [];
        public Dictionary<ulong, string> Types { get; } = [];
    }

    readonly Rpf9Keys keys;
    readonly Rpf9Names names;
    readonly List<Scope> scopes = [];
    // Each table hash to the archive it is in (the first, when several archives hold the same path).
    readonly Dictionary<ulong, int> owners = [];
    readonly HashSet<string> strings = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> learnedExtensions = [];
    readonly List<string> found = [];
    readonly List<string> archiveFiles = [];
    // While resources are mined in parallel, the paths found wait here and are added afterwards.
    ConcurrentDictionary<ulong, string>? pending;
    IProgress<Rpf9NameProgress>? progress;
    CancellationToken cancellation;

    Rpf9NameBuilder(Rpf9Keys keys, Rpf9Names? known)
    {
        this.keys = keys;
        names = new Rpf9Names();
        if (known != null)
            foreach (string path in known.Paths)
                names.Add(path);
    }

    /// <summary>The number of table entries seen, and how many of them have a path.</summary>
    public int Total => owners.Count;
    public int Named => named;
    int named;

    /// <summary>
    /// Builds the path list for the install in <paramref name="gameFolder"/>, keeping the paths in <paramref name="known"/>.
    /// </summary>
    public static Rpf9Names Build(string gameFolder, Rpf9Keys keys, Rpf9Names? known = null,
        IProgress<Rpf9NameProgress>? progress = null, CancellationToken cancellation = default) =>
        Run(gameFolder, keys, known, progress, cancellation).names;

    internal static Rpf9NameBuilder Run(string gameFolder, Rpf9Keys keys, Rpf9Names? known,
        IProgress<Rpf9NameProgress>? progress, CancellationToken cancellation, Action<string>? log = null)
    {
        var builder = new Rpf9NameBuilder(keys, known) { progress = progress, cancellation = cancellation, Log = log };
        builder.Read(gameFolder);
        builder.Match();
        return builder;
    }

    /// <summary>For each top-level archive (with its nested ones): how many entries have a path, of how many.</summary>
    internal IEnumerable<(string Archive, int Named, int Total)> Coverage() =>
        scopes.GroupBy(scope => scope.Label.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, group.Sum(scope => scope.Hashes.Count(names.Contains)), group.Sum(scope => scope.Hashes.Count)));

    // ---- Reading ----

    void Read(string gameFolder)
    {
        var archives = FindArchives(gameFolder);
        archiveFiles.AddRange(archives);
        ReadInstallStrings(gameFolder, archives, AddString);

        long totalBytes = Math.Max(1, archives.Sum(file => new FileInfo(file).Length));
        long doneBytes = 0;
        foreach (string file in archives)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var archive = Rpf9Archive.Open(file, keys);
                Walk(archive, Path.GetFileName(file), null);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
            }
            doneBytes += new FileInfo(file).Length;
            progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Reading, (double)doneBytes / totalBytes, 0, owners.Count));
        }
    }

    /// <summary>The strings in the executable (UTF-8 and UTF-16) and in the loose text files beside the archives.</summary>
    internal static void ReadInstallStrings(string gameFolder, IEnumerable<string> archives, Action<string> each)
    {
        string executable = Path.Combine(gameFolder, Rpf9Keys.ExecutableName);
        if (File.Exists(executable))
            ForEachString(File.ReadAllBytes(executable), wide: true, each);
        var looseFolders = archives.Select(Path.GetDirectoryName).Append(gameFolder).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string? folder in looseFolders)
            foreach (string file in Directory.EnumerateFiles(folder!))
                if (LooseTextExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) && new FileInfo(file).Length <= StringSourceLimit)
                    ForEachString(File.ReadAllBytes(file), wide: false, each);
    }

    /// <summary>The install's RPF9 archives, outside folders starting with a dot.</summary>
    internal static List<string> FindArchives(string gameFolder) =>
        Directory.EnumerateFiles(gameFolder, "*.rpf", SearchOption.AllDirectories)
            .Where(file => !IsHidden(gameFolder, file) && Rpf9Archive.HasMagic(file)).Order(StringComparer.OrdinalIgnoreCase).ToList();

    // Folders whose name starts with a dot (tool settings and caches) are not part of the install.
    static bool IsHidden(string root, string file) =>
        Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.'));

    void Walk(Rpf9Archive archive, string label, ulong? archiveHash)
    {
        int id = scopes.Count;
        var scope = new Scope(label, archiveHash);
        scopes.Add(scope);
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.NameHash is ulong hash)
            {
                scope.Hashes.Add(hash);
                scope.Types[hash] = entry.DetectedExtension;
                owners.TryAdd(hash, id);
            }
            string type = entry.DetectedExtension;
            bool text = TextTypes.Contains(type);
            // Resources are searched separately, once every table hash is known (see MineResources).
            if (!entry.IsResource && (text || StringTypes.Contains(type)) && entry.Compression != Rpf9Compression.Unknown
                && entry.Size <= (text ? Rpf9Archive.MemoryDecodeLimit : StringSourceLimit))
            {
                try
                {
                    AddStrings(archive.Extract(entry), wide: false);
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                }
            }
            if (entry.IsArchive)
            {
                try
                {
                    using var nested = archive.OpenNested(entry);
                    Walk(nested, label + "/" + entry.Path, entry.NameHash);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    static bool IsPathByte(byte value) => value is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9')
        or (byte)'_' or (byte)'-' or (byte)'.' or (byte)'/' or (byte)'\\' or (byte)':' or (byte)'@' or (byte)'$' or (byte)'(' or (byte)')' or (byte)'+';

    /// <summary>Keeps each run of path characters (3 to 260 long) in the data, in lower case; UTF-16 runs too if asked.</summary>
    internal void AddStrings(ReadOnlySpan<byte> data, bool wide) => ForEachString(data, wide, AddString);

    /// <summary>Calls <paramref name="each"/> with each run of path characters (3 to 260 long), and UTF-16 runs if asked.</summary>
    internal static void ForEachString(ReadOnlySpan<byte> data, bool wide, Action<string> each)
    {
        ForEachRun(data, each);
        if (!wide)
            return;
        for (int parity = 0; parity < 2; parity++)
        {
            var run = new StringBuilder();
            for (int i = parity; i + 1 <= data.Length; i += 2)
            {
                bool path = i + 1 < data.Length && data[i + 1] == 0 && IsPathByte(data[i]);
                if (path)
                {
                    run.Append((char)data[i]);
                    continue;
                }
                if (run.Length is >= 3 and <= MaxStringLength)
                    each(run.ToString());
                run.Clear();
            }
        }
    }

    /// <summary>Calls <paramref name="each"/> with each run of path characters (3 to 260 long) in the data.</summary>
    internal static void ForEachRun(ReadOnlySpan<byte> data, Action<string> each)
    {
        int start = -1;
        for (int i = 0; i <= data.Length; i++)
        {
            if (i < data.Length && IsPathByte(data[i]))
            {
                if (start < 0)
                    start = i;
                continue;
            }
            if (start >= 0 && i - start is >= 3 and <= MaxStringLength)
                each(Encoding.ASCII.GetString(data[start..i]));
            start = -1;
        }
    }

    void AddString(string text) => strings.Add(Lower(text));

    internal static string Lower(string text) => text.ToLowerInvariant().Replace('\\', '/');

    // ---- Matching ----

    void Match()
    {
        named = owners.Keys.Count(names.Contains);
        progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Matching, 0, Named, Total));
        // Paths straight from the strings, from every folder down and without their extension.
        int done = 0;
        foreach (string text in strings)
        {
            if ((++done & 0x3FFF) == 0)
            {
                cancellation.ThrowIfCancellationRequested();
                progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Matching, 0.05 * done / strings.Count, Named, Total));
            }
            TryString(text);
        }
        Log?.Invoke($"strings: {strings.Count} strings, {named} named");
        MineResources(0.05, 0.2);
        TryInParallel(TryNavmeshGrid);
        Log?.Invoke($"resources: {named} named");
        TryInParallel(TryArchiveSections);
        Log?.Invoke($"map and bounds sections: {named} named");
        var stems = Stems();
        var sweep = new List<string>(names.Paths.Where(path => owners.ContainsKey(Rpf9Names.Hash(path))));
        for (int round = 0; round < ExpansionRounds; round++)
        {
            int before = found.Count;
            SweepNumbers(sweep);
            Log?.Invoke($"round {round}: numbers swept, {found.Count - before} found");
            TryInParallel(tryPath => ApplyNameRules(sweep, tryPath));
            int sweepEnd = found.Count;
            Log?.Invoke($"round {round}: sweep of {sweep.Count} found {sweepEnd - before}");
            CombineFolders(stems, 0.25 + 0.75 * round / ExpansionRounds, 0.75 / ExpansionRounds);
            sweep = found.GetRange(before, found.Count - before);
            if (found.Count == before)
                break;
            foreach (string path in found.Skip(sweepEnd))
                foreach (string segment in path.Split('/'))
                    stems.Add(StripExtension(segment));
        }
        progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Matching, 1, Named, Total));
    }

    /// <summary>
    /// Searches the system section of every resource of a naming type (see <see cref="NamingResourceKinds"/>) for strings
    /// that are entry paths. Run once every table hash is known, each string is tried straight away and not kept: the
    /// resources hold millions of strings (bone, shader and material names besides the names of other entries), and
    /// keeping them for the expansion rounds took gigabytes. The names found still seed those rounds. The entries of each
    /// archive are mined in parallel (inflating is most of the work); the tables are only read meanwhile, and the paths
    /// found are added afterwards.
    /// </summary>
    void MineResources(double progressStart, double progressSpan)
    {
        long totalBytes = Math.Max(1, archiveFiles.Sum(file => new FileInfo(file).Length));
        long doneBytes = 0;
        pending = new();
        try
        {
            foreach (string file in archiveFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var archive = Rpf9Archive.Open(file, keys);
                    var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
                    Parallel.ForEach(archive.Entries, options, entry => Mine(archive, entry));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                }
                doneBytes += new FileInfo(file).Length;
                progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Matching, progressStart + progressSpan * doneBytes / totalBytes,
                    Named + pending.Count, Total));
            }
        }
        finally
        {
            var hits = pending;
            pending = null;
            foreach (var (hash, path) in hits.OrderBy(pair => pair.Value, StringComparer.Ordinal))
                Add(hash, path);
        }
    }

    void Mine(Rpf9Archive archive, Rpf9Entry entry)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            if (entry.IsResource && NamingResourceKinds.Contains(entry.Flags))
            {
                // A resource repeats many of its strings (bone, shader and material names); each is tried once.
                var seen = new HashSet<string>(StringComparer.Ordinal);
                ForEachRun(archive.ReadResourceSystemData(entry, ResourceStringLimit), text =>
                {
                    if (seen.Add(text))
                        TryString(Lower(text));
                });
            }
            else if (entry.IsArchive)
            {
                using var nested = archive.OpenNested(entry);
                foreach (var inner in nested.Entries)
                    Mine(nested, inner);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Tries a path; true when it names an entry that had no path yet.</summary>
    bool Try(ReadOnlySpan<byte> path)
    {
        ulong hash = Rpf9Names.HashNormalized(path);
        if (!owners.ContainsKey(hash) || names.Contains(hash))
            return false;
        if (pending != null)
            return pending.TryAdd(hash, Encoding.ASCII.GetString(path));
        Add(hash, Encoding.ASCII.GetString(path));
        return true;
    }

    void Add(ulong hash, string path)
    {
        if (!names.Add(hash, path))
            return;
        named++;
        found.Add(path);
        Learn(hash, path);
    }

    /// <summary>Notes the real extension a recognized type has, so names in other folders are tried with it.</summary>
    void Learn(ulong hash, string path)
    {
        var scope = scopes[owners[hash]];
        if (!scope.Types.TryGetValue(hash, out string? type))
            return;
        string extension = Extension(path);
        if (extension.Length == 0)
            return;
        if (!learnedExtensions.TryGetValue(type, out var set))
            learnedExtensions[type] = set = [];
        set.Add(extension);
    }

    static string Extension(string path)
    {
        int slash = path.LastIndexOf('/');
        int dot = path.LastIndexOf('.');
        return dot > slash + 1 ? path[(dot + 1)..] : "";
    }

    internal static string StripExtension(string segment)
    {
        int dot = segment.IndexOf('.');
        return dot > 0 ? segment[..dot] : segment;
    }

    void TryString(string text) => TryStringForms(text, Try);

    internal delegate bool PathCandidate(ReadOnlySpan<byte> path);

    /// <summary>
    /// Tries a string as a path: without a device or variable prefix ("platform:/", "$(target)/"), from each of its
    /// folders down, and each of those without the last extension and without all extensions.
    /// </summary>
    internal static void TryStringForms(string text, PathCandidate tryPath)
    {
        int colon = text.LastIndexOf(":/", StringComparison.Ordinal);
        int variable = text.LastIndexOf(")/", StringComparison.Ordinal);
        int start = Math.Max(colon, variable) + 2;
        if (start >= 2)
            text = text[start..];
        if (text.Length > MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[MaxStringLength + 8];
        int length = Encoding.ASCII.GetBytes(text, buffer);
        var path = Rpf9Names.Normalize(buffer[..length]);
        while (path.Length > 0)
        {
            TrySegmentForms(path, tryPath);
            int slash = path.IndexOf((byte)'/');
            if (slash < 0)
                break;
            path = path[(slash + 1)..];
        }
    }

    static void TrySegmentForms(ReadOnlySpan<byte> path, PathCandidate tryPath)
    {
        if (path.Length == 0)
            return;
        tryPath(path);
        int slash = path.LastIndexOf((byte)'/');
        int last = path.LastIndexOf((byte)'.');
        if (last > slash + 1)
        {
            tryPath(path[..last]);
            int first = path[(slash + 1)..].IndexOf((byte)'.') + slash + 1;
            if (first < last)
                tryPath(path[..first]);
        }
    }

    /// <summary>Runs a parallel search, keeping the paths it finds aside until it is done (see <see cref="Try"/>).</summary>
    void TryInParallel(Action<PathCandidate> search)
    {
        pending = new();
        try
        {
            search(Try);
        }
        finally
        {
            var hits = pending;
            pending = null;
            foreach (var (hash, path) in hits.OrderBy(pair => pair.Value, StringComparer.Ordinal))
                Add(hash, path);
        }
    }

    /// <summary>
    /// Navmesh tiles are named by their place on the map grid, as GTA V's were: <c>navmesh[x][y]</c>, shared by a tile's
    /// navmesh (<c>.znv</c>) and its <c>.zsp</c>. No string spells most of them, so every cell is tried.
    /// </summary>
    internal static void TryNavmeshGrid(PathCandidate tryPath)
    {
        const int cells = 1000;
        Parallel.For(0, cells, x =>
        {
            Span<byte> buffer = stackalloc byte[24];
            "navmesh["u8.CopyTo(buffer);
            int at = 8 + WriteNumber(buffer[8..], x);
            buffer[at++] = (byte)']';
            buffer[at++] = (byte)'[';
            for (int y = 0; y < cells; y++)
            {
                int end = at + WriteNumber(buffer[at..], y);
                buffer[end] = (byte)']';
                tryPath(buffer[..(end + 1)]);
            }
        });
    }

    /// <summary>True when a path is one of the install's entries that already has a path, or one found in this search.</summary>
    bool Known(ReadOnlySpan<byte> path)
    {
        ulong hash = Rpf9Names.HashNormalized(path);
        return names.Contains(hash) || (pending?.ContainsKey(hash) ?? false);
    }

    /// <summary>
    /// Names the bounds and maps of each map archive from the area it is named after (see
    /// <see cref="Rpf9NameRules.TryArchiveSections"/>); only archives with such entries unnamed are tried.
    /// </summary>
    void TryArchiveSections(PathCandidate tryPath)
    {
        var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.ForEach(scopes, options, scope =>
        {
            if (!scope.Types.Any(pair => pair.Value is "zbn" or "zmap" or "ztyp" && !names.Contains(pair.Key)))
                return;
            // The archives are read without the list, so a nested archive's name comes from its path hash.
            string? name = scope.ArchiveHash is ulong archiveHash ? names.Find(archiveHash) : scope.Label;
            if (name != null)
                Rpf9NameRules.TryArchiveSections(name, tryPath, Known);
        });
    }

    /// <summary>
    /// Tries what the rules in <see cref="Rpf9NameRules"/> make of each path: its variants, the parts of its secondary
    /// motion and the numbers counted on from its own.
    /// </summary>
    void ApplyNameRules(List<string> paths, PathCandidate tryPath)
    {
        var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.ForEach(paths, options, path => ApplyNameRules(path, tryPath, Known, countedRoots));
    }

    // The starts that numbers were counted on from, so a series is counted once however many of its names are found.
    readonly ConcurrentDictionary<string, byte> countedRoots = new(StringComparer.Ordinal);

    /// <summary>
    /// The rules of <see cref="Rpf9NameRules"/> for one path: its variants, the parts of its secondary motion, the
    /// numbers counted on from its own and the lettered series it is in. <paramref name="counted"/> keeps the series
    /// already counted.
    /// </summary>
    internal static void ApplyNameRules(string path, PathCandidate tryPath, PathKnown known, ConcurrentDictionary<string, byte> counted)
    {
        Rpf9NameRules.TryVariants(path, tryPath);
        Rpf9NameRules.TrySecondaryMotionParts(path, tryPath);
        if (Rpf9NameRules.TrailingNumberRoot(path) is { } root && counted.TryAdd(root, 0))
            Rpf9NameRules.CountOn(root, tryPath, known);
        if (Rpf9NameRules.LetterSeriesRoot(path) is { } series && counted.TryAdd(series + "*", 0))
            Rpf9NameRules.TryLetterSeries(series, tryPath, known);
    }

    static int WriteNumber(Span<byte> buffer, int value)
    {
        int digits = value < 10 ? 1 : value < 100 ? 2 : 3;
        for (int i = digits - 1; i >= 0; i--, value /= 10)
            buffer[i] = (byte)('0' + value % 10);
        return digits;
    }

    /// <summary>Single path segments without extensions: the names tried in the folders found.</summary>
    HashSet<string> Stems()
    {
        var stems = new HashSet<string>(StringComparer.Ordinal);
        foreach (string text in strings)
            foreach (string segment in text.Split('/', ':', '(', ')', '$'))
            {
                string stem = StripExtension(segment);
                if (stem.Length is > 0 and <= MaxSegmentLength)
                    stems.Add(stem);
                if (segment.Length is > 0 and <= MaxSegmentLength && segment != stem)
                    stems.Add(segment);
            }
        foreach (string path in names.Paths)
            foreach (string segment in path.Split('/'))
                stems.Add(StripExtension(segment));
        return stems;
    }

    /// <summary>
    /// For each digit run in the last two segments of each path (up to three digits), tries every other number of the
    /// same width: map tiles, LODs, numbered parts.
    /// </summary>
    void SweepNumbers(List<string> paths)
    {
        foreach (string path in paths)
        {
            cancellation.ThrowIfCancellationRequested();
            SweepNumbers(path, Try);
        }
    }

    /// <summary>For each digit run in the last two segments of a path (up to three digits), tries every other number of the same width.</summary>
    internal static void SweepNumbers(string path, PathCandidate tryPath)
    {
        if (path.Length > MaxStringLength)
            return;
        Span<byte> buffer = stackalloc byte[MaxStringLength + 8];
        Span<byte> original = stackalloc byte[3];
        int length = Encoding.ASCII.GetBytes(path, buffer);
        var bytes = buffer[..length];
        int from = path.LastIndexOf('/');
        from = from > 0 ? path.LastIndexOf('/', from - 1) + 1 : 0;
        for (int i = from; i < length;)
        {
            if (bytes[i] is < (byte)'0' or > (byte)'9')
            {
                i++;
                continue;
            }
            int end = i;
            while (end < length && bytes[end] is >= (byte)'0' and <= (byte)'9')
                end++;
            int width = end - i;
            if (width <= 3)
            {
                bytes[i..end].CopyTo(original);
                int count = width == 1 ? 10 : width == 2 ? 100 : 1000;
                for (int value = 0; value < count; value++)
                {
                    for (int digit = width - 1, rest = value; digit >= 0; digit--, rest /= 10)
                        bytes[i + digit] = (byte)('0' + rest % 10);
                    tryPath(bytes);
                }
                original[..width].CopyTo(bytes[i..end]);
            }
            i = end;
        }
    }

    /// <summary>
    /// Tries each stem in the folders found (and each of their tails, since nested archives and packs hash paths from
    /// their own root), with no extension and with those the unnamed entries may have, and in place of the folder of
    /// each found file (a folder per item holding files of one name, as <c>shapes/&lt;name&gt;/all</c>). Patterns behind
    /// more found paths go first, within a budget of combinations per round.
    /// </summary>
    void CombineFolders(HashSet<string> stemSet, double progressStart, double progressSpan)
    {
        var stems = stemSet.Select(stem => Encoding.ASCII.GetBytes(stem)).ToArray();
        var extensions = new HashSet<string> { "" };
        foreach (string type in scopes.SelectMany(scope => scope.Hashes.Where(hash => !names.Contains(hash)).Select(hash => scope.Types[hash])).Distinct())
        {
            if (TypeExtensions.TryGetValue(type, out var known))
                extensions.UnionWith(known.Select(extension => "." + extension));
            if (learnedExtensions.TryGetValue(type, out var learned))
                extensions.UnionWith(learned.Select(extension => "." + extension));
        }
        var allExtensions = extensions.Select(Encoding.ASCII.GetBytes).ToArray();
        byte[][] noExtension = [[]];

        // (prefix, suffix) patterns with the number of found paths behind each.
        var patterns = new Dictionary<(string Prefix, string Suffix), int>();
        patterns[("", "")] = int.MaxValue;
        foreach (ulong hash in owners.Keys)
        {
            if (names.Find(hash) is not { } path)
                continue;
            int slash = path.LastIndexOf('/');
            if (slash < 0)
                continue;
            for (int start = 0; start <= slash; start = path.IndexOf('/', start) + 1)
            {
                var key = (path[start..(slash + 1)], "");
                patterns[key] = patterns.GetValueOrDefault(key) + 1;
            }
            int parent = path.LastIndexOf('/', slash - 1);
            if (slash > 0)
            {
                var key = (path[..(parent + 1)], path[slash..]);
                patterns[key] = patterns.GetValueOrDefault(key) + 1;
            }
        }
        var work = new List<(byte[] Prefix, byte[] Suffix, byte[][] Extensions)>();
        long budget = CombinationBudget;
        foreach (var ((prefix, suffix), _) in patterns.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key.Prefix, StringComparer.Ordinal))
        {
            var forms = suffix.Length == 0 ? allExtensions : noExtension;
            long cost = (long)stems.Length * forms.Length;
            if (cost > budget)
                break;
            budget -= cost;
            work.Add((Encoding.ASCII.GetBytes(prefix), Encoding.ASCII.GetBytes(suffix), forms));
        }

        var hits = new ConcurrentDictionary<ulong, string>();
        int done = 0;
        var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        foreach (var (prefix, suffix, forms) in work)
        {
            Parallel.For(0, (stems.Length + 4095) / 4096, options, block =>
            {
                Span<byte> buffer = stackalloc byte[MaxStringLength * 2 + 16];
                prefix.CopyTo(buffer);
                int end = Math.Min(stems.Length, (block + 1) * 4096);
                for (int s = block * 4096; s < end; s++)
                {
                    byte[] stem = stems[s];
                    int baseLength = prefix.Length + stem.Length;
                    if (baseLength + suffix.Length + 8 > buffer.Length)
                        continue;
                    stem.CopyTo(buffer[prefix.Length..]);
                    suffix.CopyTo(buffer[baseLength..]);
                    baseLength += suffix.Length;
                    foreach (byte[] extension in forms)
                    {
                        extension.CopyTo(buffer[baseLength..]);
                        var candidate = buffer[..(baseLength + extension.Length)];
                        ulong hash = Rpf9Names.HashNormalized(candidate);
                        if (owners.ContainsKey(hash) && !names.Contains(hash))
                            hits.TryAdd(hash, Encoding.ASCII.GetString(candidate));
                    }
                }
            });
            if ((++done & 15) == 0)
                progress?.Report(new Rpf9NameProgress(Rpf9NameStage.Matching, progressStart + progressSpan * done / work.Count, named + hits.Count, Total));
        }
        foreach (var (hash, path) in hits)
            Add(hash, path);
        Log?.Invoke($"combine: {stems.Length} stems, {work.Count}/{patterns.Count} patterns, {extensions.Count} extensions, {hits.Count} found");
    }

    /// <summary>Diagnostics for research tools.</summary>
    internal Action<string>? Log { get; set; }
}
