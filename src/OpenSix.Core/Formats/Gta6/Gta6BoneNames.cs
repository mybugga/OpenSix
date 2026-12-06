using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Names for the bone ids GTA VI's clip dictionaries use. Most tracks name a bone by the joaat hash of its name, as
/// skeletons do (<see cref="Gta6Bone.Id"/>); clips carried over from GTA V's era (<c>_legacy</c> dictionaries) still use
/// its 16-bit bone tags, which GTA VI's skeletons store too (<see cref="Gta6Bone.Tag"/>). Both are found from the bone's
/// name, so the table only keeps names, gathered from the game's skeletons.
/// </summary>
public sealed class Gta6BoneNames
{
    const string Header = "# OpenSix GTA VI bone names v1";

    readonly Dictionary<uint, string> byId = [];
    readonly Dictionary<ushort, string> byTag = [];

    public int Count => byId.Count;

    public IEnumerable<string> Names => byId.Values;

    public Gta6BoneNames(IEnumerable<string>? names = null)
    {
        foreach (string name in names ?? [])
            Add(name);
    }

    /// <summary>Every named bone of the skeletons, with the 16-bit tags they store.</summary>
    public static Gta6BoneNames FromSkeletons(IEnumerable<Gta6Skeleton?> skeletons)
    {
        var names = new Gta6BoneNames();
        foreach (var skeleton in skeletons)
            names.Add(skeleton);
        return names;
    }

    public void Add(Gta6Skeleton? skeleton)
    {
        foreach (var bone in skeleton?.Bones ?? [])
            if (Add(bone.Name) && bone.Tag != 0)
                byTag.TryAdd(bone.Tag, bone.Name);
    }

    /// <summary>Adds a name; false when it is empty or already known.</summary>
    public bool Add(string name)
    {
        if (name.Length == 0 || !byId.TryAdd(GtaHash.Joaat(name), name))
            return false;
        byTag.TryAdd(Tag(name), name);
        return true;
    }

    public void Add(Gta6BoneNames other)
    {
        foreach (string name in other.Names)
            Add(name);
    }

    /// <summary>
    /// The name of the bone a track drives: by its 32-bit id, or, for a value that fits 16 bits, by GTA V's bone tag.
    /// Null for unknown bones and for 0, which the mover and root tracks use.
    /// </summary>
    public string? Find(uint boneId)
    {
        if (boneId == 0)
            return null;
        if (byId.TryGetValue(boneId, out string? name))
            return name;
        return boneId <= ushort.MaxValue && byTag.TryGetValue((ushort)boneId, out name) ? name : null;
    }

    /// <summary>
    /// GTA V's 16-bit bone tag of a name, which GTA VI's skeletons store beside the id: the ELF hash of the upper-cased name,
    /// modulo 0xFE8F, plus 0x170. The root bone is stored with tag 0.
    /// </summary>
    public static ushort Tag(string name)
    {
        uint hash = 0;
        foreach (char c in name.ToUpperInvariant())
        {
            hash = (hash << 4) + (byte)c;
            uint high = hash & 0xF0000000;
            if (high != 0)
                hash ^= high >> 24;
            hash &= ~high;
        }
        return (ushort)(hash % 0xFE8F + 0x170);
    }

    /// <summary>Where the names gathered from the user's game are kept, beside the archive path list.</summary>
    public static string DefaultFile => Path.Combine(AppDataFolder.Path, "Names", "gta6-bones.txt");

    /// <summary>Loads a list written by <see cref="Save"/>; a missing or unreadable file gives an empty table.</summary>
    public static Gta6BoneNames TryLoad(string file)
    {
        try
        {
            return File.Exists(file) ? new Gta6BoneNames(File.ReadLines(file).Where(line => line.Length > 0 && line[0] != '#')) : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Gta6BoneNames();
        }
    }

    public void Save(string file)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $".gta6-bones-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                writer.WriteLine(Header);
                writer.WriteLine("# Found in your own GTA VI files by OpenSix. Do not share: the names come from the game's data.");
                foreach (string name in Names.Order(StringComparer.Ordinal))
                    writer.WriteLine(name);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    /// <summary>
    /// Gathers bone names from the skeletons of a GTA VI game folder: the ped body fragments (every human and animal
    /// skeleton, which also carry garment bones) and the ped bound fragments, and, when the archive paths are known, every
    /// vehicle's own fragment (<c>&lt;name&gt;.zft</c> beside its <c>&lt;name&gt;_hi.zft</c>) in the vehicle archives.
    /// </summary>
    public static Gta6BoneNames Scan(string gameFolder, Rpf9Keys keys, Rpf9Names? paths = null, CancellationToken cancellation = default)
    {
        var names = new Gta6BoneNames();
        string packs = Path.Combine(gameFolder, "packs.rpf");
        if (File.Exists(packs))
        {
            using var archive = Rpf9Archive.Open(packs, keys);
            foreach (string nested in (string[])["packs/base/models/metaped_fragments", "packs/base/models/metaped_bounds"])
                ScanArchive(archive, nested, names, cancellation);
        }
        string levels = Path.Combine(gameFolder, "levels.rpf");
        if (paths == null || !File.Exists(levels))
            return names;
        using (var archive = Rpf9Archive.Open(levels, keys, paths))
        {
            foreach (var entry in archive.Entries.Where(entry => entry.IsArchive && entry.Path.Contains("/vehicles/", StringComparison.Ordinal)))
            {
                cancellation.ThrowIfCancellationRequested();
                using var nested = TryOpen(archive, entry);
                if (nested == null)
                    continue;
                var fragments = nested.Entries.Where(item => item.IsResource && item.Flags == Gta6DrawableFile.FragmentKind)
                    .ToDictionary(item => Path.GetFileNameWithoutExtension(item.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var (name, fragment) in fragments)
                {
                    if (!fragments.ContainsKey(name + "_hi"))
                        continue;
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var drawable in TryLoad(nested, fragment)?.Drawables ?? [])
                        names.Add(drawable.Skeleton);
                }
            }
        }
        return names;
    }

    static void ScanArchive(Rpf9Archive top, string nestedPath, Gta6BoneNames names, CancellationToken cancellation)
    {
        ulong hash = Rpf9Names.Hash(nestedPath);
        var entry = top.Entries.FirstOrDefault(item => item.IsArchive && item.NameHash == hash);
        if (entry == null)
            return;
        using var nested = top.OpenNested(entry);
        foreach (var item in nested.Entries.Where(item => item.IsResource && Gta6DrawableFile.IsDrawableKind(item.Flags)))
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var drawable in TryLoad(nested, item)?.Drawables ?? [])
                names.Add(drawable.Skeleton);
        }
    }

    static Rpf9Archive? TryOpen(Rpf9Archive top, Rpf9Entry entry)
    {
        try
        {
            return top.OpenNested(entry);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    static Gta6DrawableFile? TryLoad(Rpf9Archive archive, Rpf9Entry entry)
    {
        try
        {
            return Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }
}
