using System.Globalization;
using System.Xml.Linq;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Meta;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Reads GTA V object mods as the object porter takes them: loose models (<c>.ydr</c>, <c>.yft</c>), a folder, a .zip,
/// .rar, .7z, .oiv or .rpf of them, with their textures (<c>.ytd</c>), collisions (<c>.ybn</c>) and archetypes (<c>.ytyp</c>). What has
/// none is looked through for model files of other programs (<see cref="Gta6ObjectModelFile"/>).
/// </summary>
sealed class Gta6ObjectSource
{
    static readonly string[] Extensions = [".ydr", ".yft", ".ytd", ".ybn", ".ytyp"];
    static readonly string[] MetaIdentifiers = ["CMapTypes", "archetypes", "CBaseArchetypeDef", "CTimeArchetypeDef", "CMloArchetypeDef",
        "name", "flags", "lodDist", "textureDictionary", "physicsDictionary", "clipDictionary"];
    // Texture dictionaries with the full-size versions of a model's textures.
    static readonly string[] FullSizeSuffixes = ["+hidr", "+hifr", "+hi"];

    // Archetype flags: the object is fixed, whatever else is said; it is an object with physics (street lights and cash machines too).
    const uint FixedFlag = 0x20, DynamicFlag = 0x20000;

    sealed record Archetype(float DrawDistance, bool Moves, string TextureDictionary, string PhysicsDictionary, string ClipDictionary);

    readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Archetype> archetypes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TextureDictionary?> textures = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TextureDictionary?> stockTextures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The models' names, without extension.</summary>
    public IReadOnlyList<string> Models { get; }

    readonly IReadOnlyDictionary<string, string> modelFiles = new Dictionary<string, string>();
    readonly string source;
    readonly float? size;
    readonly string? blender;
    readonly List<string> log;
    readonly Gta6ObjectStock? stock;
    readonly bool stockTextured;

    /// <summary>
    /// Reads <paramref name="source"/>. The textures and archetypes it lacks are looked for in <paramref name="gtavFolder"/>, a
    /// GTA V installation; only the archetypes without <paramref name="stockTextured"/>. A model file is read with <paramref name="blender"/>,
    /// or the Blender that is found, and made <paramref name="size"/> metres long.
    /// </summary>
    public Gta6ObjectSource(string source, GtaVKeys? gtavKeys, List<string> log, string? gtavFolder = null, bool stockTextured = true,
        float? size = null, string? blender = null)
    {
        this.stockTextured = stockTextured;
        (this.source, this.size, this.blender, this.log) = (source, size, blender, log);
        stock = gtavFolder == null ? null : new Gta6ObjectStock(gtavFolder, gtavKeys);
        Gta6WeaponSource.VisitSource(source, gtavKeys, models: null, (name, data) =>
        {
            if (Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) && !files.TryAdd(name, data()))
                log.Add($"{name} is in the source more than once: the first is used.");
        });
        // A mod of one loose model has its textures next to it.
        if (File.Exists(source) && Path.GetExtension(source).ToLowerInvariant() is ".ydr" or ".yft")
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(source))!))
                if (Path.GetExtension(file).ToLowerInvariant() is ".ytd" or ".ybn" or ".ytyp")
                    files.TryAdd(Path.GetFileName(file), File.ReadAllBytes(file));
        Models = [.. files.Keys.Where(name => Path.GetExtension(name).ToLowerInvariant() is ".ydr" or ".yft")
            .Select(name => Path.GetFileNameWithoutExtension(name)).Where(name => !name.EndsWith("_hi", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        if (Models.Count == 0)
        {
            modelFiles = Gta6ObjectModelFile.Find(source);
            Models = [.. modelFiles.Keys.Order(StringComparer.OrdinalIgnoreCase)];
            return;
        }
        if (size != null)
            throw new InvalidOperationException("A GTA V model keeps its size; --size is for model files of other programs.");
        foreach (var (name, data) in files.Where(file => file.Key.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase)))
            ReadArchetypes(name, data, log);
        foreach (string model in Models)
            if (stock != null && !archetypes.ContainsKey(model))
                foreach (var (name, data) in stock.ArchetypesOf(model))
                    ReadArchetypes(name, data, log);
    }

    /// <summary>Whether the models are files of other programs, which say nothing of how they behave in a game.</summary>
    public bool FromModelFiles => modelFiles.Count > 0;

    /// <summary>The draw distance the mod gives a model, when it has an archetype for it.</summary>
    public float? DrawDistance(string model) => archetypes.GetValueOrDefault(model)?.DrawDistance;

    /// <summary>Whether the mod or GTA V has an archetype for a model.</summary>
    public bool Describes(string model) => archetypes.ContainsKey(model);

    /// <summary>What a model has in GTA V that ported objects don't.</summary>
    public IReadOnlyList<string> NotCarriedOver(string model, Drawable drawable)
    {
        var lost = new List<string>();
        if (FromModelFiles)
            return lost;
        if (Drawable.LoadLightCount(files[ModelFile(model)], ModelFile(model)) > 0)
            lost.Add("lights");
        if (archetypes.GetValueOrDefault(model)?.ClipDictionary is { Length: > 0 })
            lost.Add("animation");
        if (drawable.FragmentGroups.Count > 1)
            lost.Add("coming apart");
        return lost;
    }

    /// <summary>Whether a model falls and is pushed in GTA V: its archetype says so, and a <c>.yft</c> takes no force to come loose.</summary>
    public bool Moves(string model) => archetypes.GetValueOrDefault(model) is { Moves: true } &&
        (ModelFile(model) is var file && !file.EndsWith(".yft", StringComparison.OrdinalIgnoreCase) || CollisionBound.LoadMoveForce(files[file]) == 0);

    string ModelFile(string model) => files.ContainsKey(model + ".ydr") ? model + ".ydr" : model + ".yft";

    /// <summary>A model's drawable and its collision, which is the drawable's own or a <c>.ybn</c> of its name.</summary>
    public (Drawable Drawable, CollisionBound? Bound) Load(string model)
    {
        if (FromModelFiles)
            return (Gta6ObjectModelFile.Load(source, modelFiles[model], size, blender, log), null);
        string file = ModelFile(model);
        var drawable = Drawable.LoadAll(files[file], file)[0];
        var bound = CollisionBound.LoadEmbedded(files[file], file);
        foreach (string name in new[] { model, archetypes.GetValueOrDefault(model)?.PhysicsDictionary ?? "" })
            if (bound == null && files.TryGetValue(name + ".ybn", out var data))
                bound = CollisionBound.Load(data);
        return (drawable, bound);
    }

    /// <summary>
    /// A texture of <paramref name="model"/>: its full-size version when the source has one, else the drawable's own
    /// (<paramref name="embedded"/>), else one of the source's dictionaries, the model's first, else GTA V's own.
    /// </summary>
    public Texture? FindTexture(string model, TextureDictionary? embedded, string texture)
    {
        string dictionary = archetypes.GetValueOrDefault(model)?.TextureDictionary is { Length: > 0 } named ? named : model;
        string[] owners = [model, dictionary];
        return owners.SelectMany(owner => FullSizeSuffixes.Select(suffix => owner + suffix)).Select(name => In(Dictionary(name), texture)).FirstOrDefault(found => found != null)
            ?? In(embedded, texture)
            ?? owners.Concat(files.Keys.Where(name => name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).Select(name => Path.GetFileNameWithoutExtension(name)))
                .Select(name => In(Dictionary(name), texture)).FirstOrDefault(found => found != null)
            ?? owners.SelectMany(owner => FullSizeSuffixes.Append("").Select(suffix => owner + suffix))
                .Select(name => In(StockDictionary(name), texture)).FirstOrDefault(found => found != null);
    }

    static Texture? In(TextureDictionary? dictionary, string texture) =>
        dictionary?.Textures.FirstOrDefault(own => string.Equals(own.Name, texture, StringComparison.OrdinalIgnoreCase));

    TextureDictionary? Dictionary(string name)
    {
        if (!textures.TryGetValue(name, out var dictionary))
            textures[name] = dictionary = files.TryGetValue(name + ".ytd", out var data) ? TextureDictionary.Load(data) : null;
        return dictionary;
    }

    TextureDictionary? StockDictionary(string name)
    {
        if (!stockTextures.TryGetValue(name, out var dictionary))
            stockTextures[name] = dictionary = stockTextured && stock?.Read(name + ".ytd") is { } data ? TextureDictionary.Load(data) : null;
        return dictionary;
    }

    void ReadArchetypes(string file, byte[] data, List<string> log)
    {
        XDocument document;
        try
        {
            var names = new MetaNames();
            names.AddRange(MetaIdentifiers);
            names.AddRange(files.Keys.Concat(stock?.Names ?? []).Select(name => Path.GetFileNameWithoutExtension(name)));
            var meta = MetaFile.Load(data);
            document = XDocument.Parse(new MetaXmlWriter(meta, names).Write(new MetaReader(meta).ReadRoot()));
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or System.Xml.XmlException)
        {
            log.Add($"{file} can't be read ({error.Message}): default draw distances are used.");
            return;
        }
        foreach (var item in document.Descendants("archetypes").Elements("Item"))
            if (item.Element("name")?.Value is { Length: > 0 } name && float.TryParse((string?)item.Element("lodDist")?.Attribute("value"),
                NumberStyles.Float, CultureInfo.InvariantCulture, out float distance))
                archetypes.TryAdd(name, new Archetype(distance,
                    uint.TryParse((string?)item.Element("flags")?.Attribute("value"), CultureInfo.InvariantCulture, out uint flags) && (flags & (DynamicFlag | FixedFlag)) == DynamicFlag,
                    item.Element("textureDictionary")?.Value ?? "", item.Element("physicsDictionary")?.Value ?? "", item.Element("clipDictionary")?.Value ?? ""));
    }
}
