using System.Collections.Concurrent;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Paths for the hashes in GTA VI archive tables. A table keeps each entry's path only as
/// <see cref="Hash(ReadOnlySpan{char})"/> of the lower-case path from the mount root, so the paths are found by hashing
/// candidates. OpenSix ships no paths: they are gathered from the user's own game files by
/// <see cref="Rpf9NameBuilder"/> and kept in %LOCALAPPDATA%\OpenSix\Names.
/// </summary>
public sealed class Rpf9Names
{
    /// <summary>Raised when the format of the saved list or the way it is built changes, so older lists are rebuilt.</summary>
    public const int Version = 3;
    const string Tag = "# OpenSix GTA VI archive paths v";
    const string PartialTag = "# partial";

    // Paths are added from background naming while the browser reads them.
    readonly ConcurrentDictionary<ulong, string> paths;
    readonly List<string> added = [];

    public Rpf9Names() => paths = new();

    Rpf9Names(int capacity) => paths = new(Environment.ProcessorCount, capacity);

    public int Count => paths.Count;

    /// <summary>
    /// True for a list holding only what was found in the archives opened so far, before <see cref="Rpf9NameBuilder"/>
    /// went through the whole install; saved with it, so the build still runs next time.
    /// </summary>
    public bool IsPartial { get; set; }

    /// <summary>The paths in the order they were added, from <paramref name="start"/> on: lets readers keep up with new ones.</summary>
    internal List<string> AddedSince(int start)
    {
        lock (added)
            return start < added.Count ? added.GetRange(start, added.Count - start) : [];
    }

    /// <summary>Where the paths found in the user's game files are kept.</summary>
    public static string DefaultFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-paths.txt");

    static readonly Lock sharedLock = new();
    static WeakReference<Rpf9Names>? shared;
    static (string Path, DateTime Written, long Length) sharedFrom;

    /// <summary>
    /// The list of <see cref="DefaultFile"/>, to read only: the one given before while somebody still holds it and its file
    /// is the same. A vehicle install opened its archives some hundreds of times and loaded the list for each (0.4 s).
    /// </summary>
    public static Rpf9Names Shared()
    {
        var file = new FileInfo(DefaultFile);
        var from = (file.FullName, file.Exists ? file.LastWriteTimeUtc : default, file.Exists ? file.Length : 0);
        lock (sharedLock)
        {
            if (sharedFrom == from && shared != null && shared.TryGetTarget(out var held))
                return held;
            var names = TryLoad(file.FullName);
            (shared, sharedFrom) = (new WeakReference<Rpf9Names>(names), from);
            return names;
        }
    }

    /// <summary>
    /// The table's path hash: MurmurHash3 (x64, 128-bit, the first 64 bits, seed 0) of the path in lower case with
    /// forward slashes, as <c>data/version.txt</c> or <c>levels/americas/props/signs/am_signs_roadside</c>.
    /// </summary>
    public static ulong Hash(ReadOnlySpan<char> path)
    {
        Span<byte> buffer = path.Length <= 512 ? stackalloc byte[path.Length * 3] : new byte[Encoding.UTF8.GetMaxByteCount(path.Length)];
        int length = Encoding.UTF8.GetBytes(path, buffer);
        return HashNormalized(Normalize(buffer[..length]));
    }

    /// <summary>Lower-cases ASCII letters, turns '\' into '/' and drops leading slashes, in place.</summary>
    internal static Span<byte> Normalize(Span<byte> path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            byte value = path[i];
            if (value is >= (byte)'A' and <= (byte)'Z')
                path[i] = (byte)(value | 0x20);
            else if (value == '\\')
                path[i] = (byte)'/';
        }
        int start = 0;
        while (start < path.Length && path[start] == '/')
            start++;
        return path[start..];
    }

    /// <summary>The hash of a path already in lower case with forward slashes.</summary>
    internal static ulong HashNormalized(ReadOnlySpan<byte> path) => Murmur3.Hash64(path);

    /// <summary>Adds a path, stored in lower case; false when its hash already has one.</summary>
    public bool Add(string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        return normalized.Length > 0 && Add(Hash(normalized), normalized);
    }

    internal bool Add(ulong hash, string path)
    {
        if (!paths.TryAdd(hash, path))
            return false;
        lock (added)
            added.Add(path);
        return true;
    }

    /// <summary>Adds the paths of another list; the number that were new.</summary>
    public int AddRange(Rpf9Names other) => other.paths.Count(pair => Add(pair.Key, pair.Value));

    public bool Contains(ulong hash) => paths.ContainsKey(hash);

    /// <summary>The path for a table hash, or null.</summary>
    public string? Find(ulong hash) => paths.GetValueOrDefault(hash);

    public IEnumerable<string> Paths => paths.Values;

    /// <summary>
    /// The version a saved list was written with, or 0 when there is none or it cannot be read. A list in the Names folder
    /// that the user has no file of is read from the build's embedded copy, if any (<see cref="NameLists"/>).
    /// </summary>
    public static int SavedVersion(string file)
    {
        string? first = NameLists.ReadFirstLine(file);
        return first != null && first.StartsWith(Tag, StringComparison.Ordinal) && int.TryParse(first.AsSpan(Tag.Length), out int version)
            ? version : 0;
    }

    /// <summary>
    /// Loads a list written by <see cref="Save"/> (one path per line); a missing file gives an empty list. A list in the
    /// Names folder that the user has no file of is read from the build's embedded copy, if any (<see cref="NameLists"/>).
    /// <paramref name="progress"/> hears the fraction of the paths taken in so far.
    /// </summary>
    public static Rpf9Names Load(string file, IProgress<double>? progress = null) => Load(NameLists.ReadAllLines(file), progress);

    /// <summary>Loads a list from its lines, as <see cref="Load(string, IProgress{double}?)"/>.</summary>
    public static Rpf9Names Load(string[] lines, IProgress<double>? progress = null)
    {
        if (lines.Length == 0)
            return new Rpf9Names();
        // A list holds about a million paths and is loaded as the game opens: the paths are normalized and hashed in
        // parallel, then added in file order, as Add would.
        var normalized = new string?[lines.Length];
        var hashes = new ulong[lines.Length];
        const int chunk = 16 * 1024;
        int hashed = 0;
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, lines.Length, chunk), range =>
        {
            for (int index = range.Item1; index < range.Item2; index++)
            {
                string line = lines[index];
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string path = IsNormalized(line) ? line : line.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                if (path.Length == 0)
                    continue;
                normalized[index] = path;
                hashes[index] = Hash(path);
            }
            progress?.Report(0.5 * Interlocked.Add(ref hashed, range.Item2 - range.Item1) / lines.Length);
        });
        var names = new Rpf9Names(lines.Length);
        var added = new List<string>(lines.Length);
        for (int index = 0; index < lines.Length; index++)
        {
            if (normalized[index] is { } path)
            {
                if (names.paths.TryAdd(hashes[index], path))
                    added.Add(path);
            }
            else if (lines[index] == PartialTag)
                names.IsPartial = true;
            if (progress != null && (index + 1) % (4 * chunk) == 0)
                progress.Report(0.5 + 0.5 * (index + 1) / lines.Length);
        }
        names.added.AddRange(added);
        progress?.Report(1);
        return names;
    }

    /// <summary>True for a path <see cref="Add(string)"/> keeps as it is: ASCII, lower case, forward slashes, no leading slash.</summary>
    static bool IsNormalized(string path)
    {
        if (path.Length == 0 || path[0] == '/')
            return false;
        foreach (char value in path)
            if (value is >= 'A' and <= 'Z' or '\\' or > '\x7F')
                return false;
        return true;
    }

    public static Rpf9Names TryLoad(string file, IProgress<double>? progress = null)
    {
        try
        {
            return Load(file, progress);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Rpf9Names();
        }
    }

    /// <summary>Writes the paths, sorted, through a temporary file so a failure never leaves half a list.</summary>
    public void Save(string file)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".gta6-paths-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                writer.WriteLine(Tag + Version);
                writer.WriteLine("# Found in your own GTA VI files by OpenSix. Do not share: the names come from the game's data.");
                if (IsPartial)
                    writer.WriteLine(PartialTag);
                foreach (string path in paths.Values.Order(StringComparer.Ordinal))
                    writer.WriteLine(path);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
