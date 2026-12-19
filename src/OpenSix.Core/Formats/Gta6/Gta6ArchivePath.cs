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
        if (File.Exists(full) && Rpf9Archive.HasMagic(full))
            return (full, "");
        string[] parts = full.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i > 0; i--)
        {
            string candidate = string.Join(Path.DirectorySeparatorChar, parts.Take(i));
            if (candidate.EndsWith(':'))
                candidate += Path.DirectorySeparatorChar;
            if (File.Exists(candidate))
                return Rpf9Archive.HasMagic(candidate) ? (candidate, string.Join('/', parts.Skip(i))) : null;
        }
        return null;
    }

    /// <summary>Opens the archives a path goes through and finds its entry. Dispose to close them.</summary>
    public static Gta6ArchivePath Open(string path, Rpf9Keys keys, Rpf9Names? names = null)
    {
        var (diskPath, inner) = Split(path) ?? throw new FileNotFoundException($"{path} doesn't go through a GTA VI archive on disk.");
        if (inner.Length == 0)
            throw new ArgumentException($"{path} is an archive; name a file inside it.");
        var archives = new List<Rpf9Archive> { Rpf9Archive.Open(diskPath, keys, names) };
        try
        {
            var location = new List<int>();
            string[] parts = inner.Split('/');
            int at = 0;
            while (true)
            {
                var archive = archives[^1];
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
                location.Add(found.Index);
                at += used;
                if (at == parts.Length)
                    return new Gta6ArchivePath(diskPath, location, archive, found, inner, archives);
                archives.Add(archive.OpenNested(found));
            }
        }
        catch
        {
            foreach (var archive in archives)
                archive.Dispose();
            throw;
        }
    }

    /// <summary>Opens a path that names an archive (on disk or nested), for listing.</summary>
    public static (Rpf9Archive Archive, Action Close) OpenArchive(string path, Rpf9Keys keys, Rpf9Names? names = null)
    {
        var (diskPath, inner) = Split(path) ?? throw new FileNotFoundException($"{path} doesn't go through a GTA VI archive on disk.");
        if (inner.Length == 0)
        {
            var top = Rpf9Archive.Open(diskPath, keys, names);
            return (top, top.Dispose);
        }
        var found = Open(path, keys, names);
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
        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(name[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hash))
            return archive.Entries.FirstOrDefault(e => e.NameHash == hash);
        return archive.Entries.FirstOrDefault(e => string.Equals(e.Path, name, StringComparison.OrdinalIgnoreCase))
            ?? (name.Contains('/') ? null : archive.Entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e.Path), name, StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose()
    {
        for (int i = opened.Count - 1; i >= 0; i--)
            opened[i].Dispose();
    }
}
