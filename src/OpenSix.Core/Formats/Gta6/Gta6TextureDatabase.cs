using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// All of a GTA VI install's texture database files (<c>data/ttdb</c> and each pack's <c>data/ttdb</c>), found by texture
/// name hash. Most prop, vehicle, ped and map textures are kept here rather than in the archives; drawables name them by
/// the hash (see <see cref="Gta6Shader.TextureHashes"/>). The files' indexes are read the first time a texture is looked
/// up (about 12 MB over some 60 files); textures are decoded on demand and the last few kept.
/// </summary>
public sealed class Gta6TextureDatabase
{
    const int CachedTextures = 64;

    readonly string gameFolder;
    readonly bool withMods;
    readonly object gate = new();
    List<Gta6TexturePack>? packs;
    Dictionary<ulong, (int Pack, int Texture)>? index;
    readonly Dictionary<(ulong, int), Texture?> cache = [];
    readonly Queue<(ulong, int)> cacheOrder = new();

    /// <param name="withMods">Have the textures as the game loads them, with what mods and the user added and replaced; else the game's own.</param>
    public Gta6TextureDatabase(string gameFolder, bool withMods = false) => (this.gameFolder, this.withMods) = (gameFolder, withMods);

    /// <summary>The install's folder (the one holding data/ttdb).</summary>
    public string GameFolder => gameFolder;

    /// <summary>The name hash database textures are found by: the RPF9 path hash of the name.</summary>
    public static ulong NameHash(string name) => Rpf9Names.Hash(name);

    /// <summary>The texture database files of a GTA VI install, base game first.</summary>
    public static IReadOnlyList<string> FindFiles(string gameFolder)
    {
        var files = new List<string>();
        void Add(string folder)
        {
            if (Directory.Exists(folder))
                files.AddRange(Directory.EnumerateFiles(folder, "*.ttpf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase));
        }
        Add(Path.Combine(gameFolder, "data", "ttdb"));
        string packFolder = Path.Combine(gameFolder, "pack");
        if (Directory.Exists(packFolder))
            foreach (string pack in Directory.EnumerateDirectories(packFolder).Order(StringComparer.OrdinalIgnoreCase))
                Add(Path.Combine(pack, "data", "ttdb"));
        return files;
    }

    /// <summary>Whether the install has any texture database files.</summary>
    public bool Exists => FindFiles(gameFolder).Count > 0;

    /// <summary>The number of textures in the install's database files (reads their indexes).</summary>
    public int Count
    {
        get
        {
            lock (gate)
                return Index().Count;
        }
    }

    /// <summary>The file and entry holding the texture with this name hash, or null.</summary>
    public (Gta6TexturePack Pack, Gta6PackedTexture Texture)? Find(ulong hash)
    {
        lock (gate)
        {
            if (!Index().TryGetValue(hash, out var at))
                return null;
            var pack = packs![at.Pack];
            return (pack, pack.Textures[at.Texture]);
        }
    }

    /// <summary>
    /// Decodes the texture with this name hash, with mips no larger than <paramref name="maxSize"/> pixels when positive.
    /// Null when no database file has it, or it can't be decoded (BCPack or an unknown layout).
    /// </summary>
    public Texture? TryRead(ulong hash, string name, int maxSize = 0)
    {
        if (Find(hash) is not var (pack, entry))
            return null;
        lock (gate)
            if (cache.TryGetValue((hash, maxSize), out var cached))
                return cached is null ? null : cached with { Name = name };
        Texture? texture;
        try
        {
            texture = pack.ReadTexture(entry, name, out _, maxSize);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            texture = null;
        }
        lock (gate)
        {
            if (cache.TryAdd((hash, maxSize), texture))
            {
                cacheOrder.Enqueue((hash, maxSize));
                if (cacheOrder.Count > CachedTextures)
                    cache.Remove(cacheOrder.Dequeue());
            }
        }
        return texture;
    }

    Dictionary<ulong, (int Pack, int Texture)> Index()
    {
        if (index != null)
            return index;
        packs = [];
        var built = new Dictionary<ulong, (int Pack, int Texture)>();
        foreach (string file in FindFiles(gameFolder))
        {
            Gta6TexturePack pack;
            try
            {
                pack = Gta6TexturePack.Open(withMods ? Gta6ModsArchive.TexturesPath(gameFolder, Path.Combine(gameFolder, ModsFolder.FolderName), Path.GetRelativePath(gameFolder, file)) : file);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            int number = packs.Count;
            packs.Add(pack);
            for (int i = 0; i < pack.Hashes.Count; i++)
                built.TryAdd(pack.Hashes[i], (number, i));
        }
        return index = built;
    }
}
