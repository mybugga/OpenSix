using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Everything a model port can be told (<see cref="Gta6ModelPort"/>): the model, which of the source's parts go where, how
/// they are fitted, built and textured. Saved as JSON; the converter's older configs (<c>converter/models/*.json</c>:
/// parts, map, variants, layers, like, fit_to, retarget, normal_maps) load too.
/// </summary>
public sealed class Gta6PortOptions
{
    /// <summary>The new ped model name (spawned by it). Must land in a rewritable part of kitped_definitions.</summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// A GTA V ped folder (.ydd parts, .yft skeleton, .ytd textures), or a model file (<see cref="Gta6PortSource.ModelExtensions"/>:
    /// FBX, glTF, VRM, .blend, OBJ, Collada, USD, 3DS, PLY, STL), rigged or not (<see cref="Rig"/>).
    /// </summary>
    public string Source { get; set; } = "";
    /// <summary>For a single-file ped (every component in one .ydd): that file's name in <see cref="Source"/>.</summary>
    public string? SourceDictionary { get; set; }
    /// <summary><c>male</c> or <c>female</c>: the GTA VI body the model is fitted to and its parts are built on.</summary>
    public string Body { get; set; } = "male";
    /// <summary>
    /// The GTA VI ped whose parts and kit the model takes over (it looks like the model afterwards). Pick one whose parts no
    /// other ped wears and that the game doesn't load at start.
    /// </summary>
    public string Donor { get; set; } = "ex_dtchdt_m_00";
    /// <summary>The GTA VI ped whose skeleton the model is posed to (its rest pose).</summary>
    public string FitTo { get; set; } = "player_story000_01";
    /// <summary>
    /// The model's size in game (its outfit's scale; 1 is a GTA VI ped's own). Every model is built on GTA VI's adult body,
    /// which stretches a small character (a Minion, Baby Groot) to a grown-up's height; this makes it somewhat smaller.
    /// The game's own peds use 0.86 to 1.11, and a Minion at 0.53 came out full size (2026-12-14).
    /// </summary>
    public float Scale { get; set; } = 1;
    public List<Gta6PortPart> Parts { get; set; } = [];
    /// <summary>
    /// The template's parts the model has nothing for: each is built empty (one triangle of no size to speak of), so the
    /// template's own part is gone and nothing is drawn twice.
    /// </summary>
    public List<string> Hide { get; set; } = [];
    public Gta6PortFitOptions Fit { get; set; } = new();
    public Gta6PortRigOptions Rig { get; set; } = new();
    public Gta6PortMeshOptions Mesh { get; set; } = new();
    public Gta6PortTextureOptions Textures { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));

    /// <summary>Reads options, or a converter config (relative paths resolved from its folder).</summary>
    public static Gta6PortOptions Load(string path)
    {
        var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object.");
        bool converter = node.ContainsKey("map") && node["parts"] is JsonArray { Count: > 0 } list && list[0] is JsonValue;
        var options = converter ? FromConverterConfig(node) : node.Deserialize<Gta6PortOptions>(Json) ?? new Gta6PortOptions();
        // Relative sources: from the file's folder (a converter config's, models/, from the converter folder above it).
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (options.Source.Length > 0 && !Path.IsPathRooted(options.Source))
            options.Source = Path.GetFullPath(Path.Combine(converter ? Path.Combine(folder, "..") : folder, options.Source));
        return options;
    }

    // The converter's config: {"name", "source", "parts": [drawables], "map": {drawable: target | [targets]},
    // "variants": {drawable: letter}, "layers": {drawable: [n]}, "like", "fit_to", "retarget", "normal_maps"}.
    static Gta6PortOptions FromConverterConfig(JsonObject node)
    {
        var options = new Gta6PortOptions
        {
            Name = (string?)node["name"] ?? "",
            Source = (string?)node["source"] ?? "",
            Donor = (string?)node["like"] ?? "ex_dtchdt_m_00",
            FitTo = (string?)node["fit_to"] ?? "player_story000_01",
        };
        options.Fit.Retarget = (bool?)node["retarget"] ?? true;
        options.Textures.NormalMaps = (string?)node["normal_maps"] == "own" ? Gta6PortNormalMaps.Own : Gta6PortNormalMaps.Legacy;
        var map = node["map"] as JsonObject ?? [];
        foreach (var drawable in (node["parts"] as JsonArray ?? []).Select(p => (string?)p).OfType<string>())
        {
            var targets = map[drawable] switch
            {
                JsonArray array => array.Select(t => (string?)t).OfType<string>().ToList(),
                JsonValue value => [(string)value!],
                _ => new List<string>(),
            };
            options.Parts.Add(new Gta6PortPart
            {
                Drawable = drawable,
                Variant = (string?)node["variants"]?[drawable] ?? "a",
                Layers = (node["layers"]?[drawable] as JsonArray)?.Select(l => (int)l!).ToArray(),
                Targets = targets,
                Enabled = targets.Count > 0,
            });
        }
        return options;
    }
}

/// <summary>One drawable of the source and the donor parts it is built into.</summary>
public sealed class Gta6PortPart
{
    /// <summary>The source drawable (<c>uppr_001_u</c>), or a mesh name for a model file.</summary>
    public string Drawable { get; set; } = "";
    /// <summary>Its texture variant letter: <c>uppr_diff_001_&lt;variant&gt;_*.ytd</c>.</summary>
    public string Variant { get; set; } = "a";
    /// <summary>The material layers kept (all when null). Hair shells that need transparency look like a helmet.</summary>
    public int[]? Layers { get; set; }
    /// <summary>The donor's parts this drawable becomes (each entry of each: +hi/+lo levels, variants).</summary>
    public List<string> Targets { get; set; } = [];
    public bool Enabled { get; set; } = true;
}

public sealed class Gta6PortFitOptions
{
    /// <summary>Move the vertices onto GTA VI's body proportions (else they keep the model's own).</summary>
    public bool Retarget { get; set; } = true;
    /// <summary>Turn the limbs to GTA VI's rest pose in Blender before building.</summary>
    public bool PoseLimbs { get; set; } = true;
}

public enum Gta6PortRigMode
{
    /// <summary>The model's own skeleton when its main bones are found by name, else a new one (<see cref="Gta6AutoRig"/>).</summary>
    Auto,
    /// <summary>Always a new skeleton, the model's own (if any) left out.</summary>
    Always,
    /// <summary>Only the model's own skeleton, whatever of it is found.</summary>
    Never,
}

/// <summary>How a model file gets its skeleton (GTA V ped folders have theirs).</summary>
public sealed class Gta6PortRigOptions
{
    public Gta6PortRigMode Mode { get; set; } = Gta6PortRigMode.Auto;
    /// <summary>For a new skeleton: pieces that mostly follow one bone follow only that one (robots, armour), without bending.</summary>
    public bool Stiff { get; set; }
    /// <summary>
    /// For a new skeleton: marker places to use instead of the ones it finds (<see cref="Gta6AutoRig.MarkerNames"/>: chin,
    /// L.shoulder, R.knee...), each [x, y, z] in the model's own space as Blender shows it (Z up), in metres.
    /// </summary>
    public Dictionary<string, float[]>? Markers { get; set; }
}

public sealed class Gta6PortMeshOptions
{
    /// <summary>Leave out triangles whose colour map is see-through (hair cards, fringes).</summary>
    public bool CutOut { get; set; } = true;
    /// <summary>The alpha (0-1) under which a triangle counts as see-through.</summary>
    public float CutOutThreshold { get; set; } = 0.5f;
    /// <summary>Vertex data the source lacks takes the template's most common value (else its nearest vertex's marks).</summary>
    public bool UniformTemplateElements { get; set; } = true;
    /// <summary>Per level of detail (part, +hi... as the template has them), the cell size in metres to simplify by; 0 keeps.</summary>
    public float[]? Simplify { get; set; }
    /// <summary>Leave out source geometries lying mostly outside the region of the donor part they replace.</summary>
    public bool KeepToTemplateRegion { get; set; }
    /// <summary>Push vertices out over the replaced part's surface (garments over a body).</summary>
    public bool FitOverTemplate { get; set; }
    /// <summary>Give vertices near the replaced part its skin weights.</summary>
    public bool TransferWeights { get; set; }
}

public enum Gta6PortNormalMaps
{
    /// <summary>The game's legacy peds' normal map (proven to look right).</summary>
    Legacy,
    /// <summary>Each part's own GTA V normal map (can turn faces into masks and low-poly parts faceted).</summary>
    Own,
    /// <summary>A flat one (no surface detail).</summary>
    Flat,
}

public enum Gta6PortMaterial
{
    /// <summary>The game's legacy peds' material map (proven to look right).</summary>
    Legacy,
    /// <summary>None, as the game's own heads have (a pale mask on the legacy template).</summary>
    Skin,
}

public sealed class Gta6PortTextureOptions
{
    /// <summary>Largest texture side; bigger colour maps are scaled down to it.</summary>
    public int MaxSize { get; set; } = 2048;
    public Gta6PortNormalMaps NormalMaps { get; set; } = Gta6PortNormalMaps.Legacy;
    public Gta6PortMaterial Material { get; set; } = Gta6PortMaterial.Legacy;
}
