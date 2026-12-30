using System.Globalization;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A file inside GTA VI archives, found from a path such as <c>C:\Game\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft</c>:
/// the archive on disk, then any archives nested in it, then the entry. Each part after the archive on disk is matched
/// against the entries' names (a nested archive's name may itself contain folders, such as <c>models/weapons.rpf</c>);
/// <c>#&lt;index&gt;</c> or <c>0x&lt;name hash&gt;</c> also name an entry.
/// </summary>
public sealed class Gta6ArchivePath : IDisposable
{
    const string HashPrefix = "0x";

    readonly List<Rpf9Archive> opened = [];

    /// <summary>The archive file on disk.</summary>
    public string DiskPath { get; }
    /// <summary>The entry indexes leading from the archive on disk to the entry: one per nested archive, then the entry's.</summary>
    public IReadOnlyList<int> Location { get; }
    /// <summary>The archive holding the entry (the archive on disk, or one nested in it).</summary>
    public Rpf9Archive Archive { get; }
    public Rpf9Entry Entry { get; }
    /// <summary>The path inside the archive on disk, with forward slashes.</summary>
    public string Inner { get; }

    Gta6ArchivePath(string diskPath, List<int> location, Rpf9Archive archive, Rpf9Entry entry, string inner, List<Rpf9Archive> archives)
    {
        (DiskPath, Location, Archive, Entry, Inner) = (diskPath, location, archive, entry, inner);
        opened = archives;
    }

    /// <summary>Splits a path at the archive file on disk it goes through. Null when none of its parts is a file.</summary>
    public static (string DiskPath, string Inner)? Split(string path)
    {
        string full = Path.GetFullPath(path);
        if (Rpf9Overlay.Exists(full) && Rpf9Archive.HasMagic(full))
            return (full, "");
        string[] parts = full.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i > 0; i--)
        {
            string candidate = string.Join(Path.DirectorySeparatorChar, parts.Take(i));
            if (candidate.EndsWith(':'))
                candidate += Path.DirectorySeparatorChar;
            if (Rpf9Overlay.Exists(candidate))
                return Rpf9Archive.HasMagic(candidate) ? (candidate, string.Join('/', parts.Skip(i))) : null;
        }
        return null;
    }

    /// <summary>
    /// Opens the archives a path goes through and finds its entry; with the <paramref name="changes"/> of a mods folder, as the
    /// game then loads them. Dispose to close them.
    /// </summary>
    public static Gta6ArchivePath Open(string path, Rpf9Keys keys, Rpf9Names? names = null, Rpf9Changes? changes = null)
    {
        var (diskPath, inner) = Split(path) ?? throw new FileNotFoundException($"{path} doesn't go through a GTA VI archive on disk.");
        if (inner.Length == 0)
            throw new ArgumentException($"{path} is an archive; name a file inside it.");
        var archives = new List<Rpf9Archive> { Rpf9Archive.Open(diskPath, keys, names, changes) };
        try
        {
            var way = Follow(archives[0], inner, (archive, entry) =>
            {
                archives.Add(archive.OpenNested(entry));
                return archives[^1];
            });
            return new Gta6ArchivePath(diskPath, [.. way.Select(step => step.Entry.Index)], way[^1].Archive, way[^1].Entry, inner, archives);
        }
        catch
        {
            foreach (var archive in archives)
                archive.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The entries that a path inside an archive leads through, each with the archive it is in: nested ones, which
    /// <paramref name="open"/> opens, then the one it names.
    /// </summary>
    internal static IReadOnlyList<(Rpf9Archive Archive, Rpf9Entry Entry)> Follow(Rpf9Archive archive, string inner, Func<Rpf9Archive, Rpf9Entry, Rpf9Archive> open)
    {
        var way = new List<(Rpf9Archive, Rpf9Entry)>();
        string[] parts = inner.Split('/');
        for (int at = 0; ;)
        {
            // The longest run of parts that names an entry: a nested archive (go into it) or, at the end, the file.
            Rpf9Entry? found = null;
            int used = 0;
            for (int count = parts.Length - at; count >= 1 && found == null; count--)
            {
                string candidate = string.Join('/', parts.Skip(at).Take(count));
                var entry = Find(archive, candidate);
                if (entry != null && (at + count == parts.Length || entry.IsArchive))
                    (found, used) = (entry, count);
            }
            if (found == null)
                throw new FileNotFoundException($"{archive.Name} has no {string.Join('/', parts.Skip(at))}. Use `opensix gta6 ls` to see its entries.");
            way.Add((archive, found));
            at += used;
            if (at == parts.Length)
                return way;
            archive = open(archive, found);
        }
    }

    /// <summary>
    /// Whether two paths inside an archive lead to the same file of it, or of an archive in it. (A part whose name wasn't known
    /// yet is its hash.)
    /// </summary>
    internal static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
        || ((HasHash(a) || HasHash(b)) && Named(a).Intersect(Named(b)).Any());

    static bool HasHash(string inner) => inner.Contains(HashPrefix, StringComparison.OrdinalIgnoreCase);

    // The files that a path can mean, each with the archive it is in (0 for none): names have folders of their own, so it can
    // be split at each, and the table's name may lack the extension (Rpf9Archive.Find).
    static IEnumerable<(ulong Archive, ulong File)> Named(string inner)
    {
        string[] parts = inner.Split('/');
        IEnumerable<ulong> Hashes(Range range)
        {
            string name = string.Join('/', parts[range]);
            return HashIn(name) is { } hash ? [hash] : [Rpf9Names.Hash(name), Rpf9Names.Hash(Path.ChangeExtension(name, null))];
        }
        return Hashes(..).Select(file => (0UL, file)).Concat(
            from at in Enumerable.Range(1, parts.Length - 1) from archive in Hashes(..at) from file in Hashes(at..) select (archive, file));
    }

    static ulong? HashIn(string name) => name.StartsWith(HashPrefix, StringComparison.OrdinalIgnoreCase)
        && ulong.TryParse(name.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hash) ? hash : null;

    /// <summary>Opens a path that names an archive (on disk or nested), for listing; with <paramref name="changes"/>, as <see cref="Open"/> does.</summary>
    public static (Rpf9Archive Archive, Action Close) OpenArchive(string path, Rpf9Keys keys, Rpf9Names? names = null, Rpf9Changes? changes = null)
    {
        var (diskPath, inner) = Split(path) ?? throw new FileNotFoundException($"{path} doesn't go through a GTA VI archive on disk.");
        if (inner.Length == 0)
        {
            var top = Rpf9Archive.Open(diskPath, keys, names, changes);
            return (top, top.Dispose);
        }
        var found = Open(path, keys, names, changes);
        if (!found.Entry.IsArchive)
        {
            found.Dispose();
            throw new ArgumentException($"{path} is a file, not an archive.");
        }
        var nested = found.Archive.OpenNested(found.Entry);
        return (nested, () => { nested.Dispose(); found.Dispose(); });
    }

    /// <summary>The entry's contents, inflated (a resource's two sections).</summary>
    public byte[] Extract() => Archive.Extract(Entry);

    static Rpf9Entry? Find(Rpf9Archive archive, string name)
    {
        if (name.StartsWith('#') && int.TryParse(name[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            return index >= 0 && index < archive.Entries.Count ? archive.Entries[index] : null;
        if (HashIn(name) is { } hash)
            return archive.Entries.FirstOrDefault(e => e.NameHash == hash);
        return archive.Find(name)
            ?? (name.Contains('/') ? null : archive.Entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e.Path), name, StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose()
    {
        for (int i = opened.Count - 1; i >= 0; i--)
            opened[i].Dispose();
    }
}
