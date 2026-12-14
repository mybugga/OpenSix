using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a row of a GTA V ped import does to the GTA VI ped.</summary>
public enum Gta6ImportKind
{
    /// <summary>A top (T-shirt, shirt, tank top ...) replaced by the source's upper body (<c>uppr</c>, or <c>jbib</c>).</summary>
    Top,
    /// <summary>An outer layer (jacket, coat, vest, hoodie worn over a top), replaced only when chosen.</summary>
    OuterTop,
    /// <summary>Trousers, jeans or shorts replaced by the source's lower body (<c>lowr</c>).</summary>
    Bottom,
    /// <summary>Shoes or boots replaced by the source's feet (<c>feet</c>).</summary>
    Shoes,
    /// <summary>The target's head reshaped to the source's (<c>head</c>) and its face texture repainted.</summary>
    Head,
    /// <summary>The skin tone of the bare hands, arms and legs: the GTA VI skin variant nearest the source's skin.</summary>
    Skin,
    /// <summary>A hair groom replaced by a short groom's strands.</summary>
    Hair,
    /// <summary>A beard groom replaced by the shortest stubble's strands.</summary>
    Beard,
    /// <summary>The iris recoloured.</summary>
    Eyes,
}

/// <summary>A component of a GTA V ped: <c>uppr_000_u.ydd</c> with its first diffuse texture <c>uppr_diff_000_a_uni.ytd</c>.</summary>
/// <param name="Slot">The component slot: <c>head</c>, <c>berd</c>, <c>hair</c>, <c>uppr</c>, <c>lowr</c>, <c>hand</c>, <c>feet</c>,
/// <c>teef</c>, <c>accs</c>, <c>task</c>, <c>decl</c>, <c>jbib</c>.</param>
public sealed record Gta6SourceComponent(string Slot, int Index, string DrawablePath, string? TexturePath)
{
    public string Name => Path.GetFileNameWithoutExtension(DrawablePath);
}

/// <summary>
/// A GTA V ped to import: its component drawables (<c>&lt;slot&gt;_&lt;nnn&gt;_&lt;u|r&gt;.ydd</c>) and diffuse texture
/// dictionaries (<c>&lt;slot&gt;_diff_&lt;nnn&gt;_&lt;variant&gt;_&lt;race&gt;.ytd</c>), as an add-on ped folder holds them (in a sub-folder
/// named after the ped, beside its <c>.yft</c> skeleton and <c>.ymt</c> metadata), or single parts.
/// </summary>
public sealed class Gta6PedSource
{
    static readonly Regex DrawableName = new(@"^(?<slot>[a-z]+)_(?<index>\d{3})_[a-z]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex TextureName = new(@"^(?<slot>[a-z]+)_diff_(?<index>\d{3})_(?<variant>[a-z])_[a-z]+\d*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The slots a GTA V ped's components fill.</summary>
    public static readonly IReadOnlyList<string> Slots = ["head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib"];

    public string Name { get; }
    /// <summary>The ped's fragment (<c>.yft</c>), which holds its skeleton; null when there is none.</summary>
    public string? SkeletonPath { get; }
    /// <summary>The ped's metadata (<c>.ymt</c>); null when there is none.</summary>
    public string? MetadataPath { get; }
    /// <summary>Every component found, by slot then index.</summary>
    public IReadOnlyList<Gta6SourceComponent> Components { get; }

    Gta6PedSource(string name, string? skeleton, string? metadata, IReadOnlyList<Gta6SourceComponent> components)
    {
        Name = name;
        SkeletonPath = skeleton;
        MetadataPath = metadata;
        Components = components;
    }

    /// <summary>A source made of the given component files (tests, single parts).</summary>
    public static Gta6PedSource FromFiles(string name, IEnumerable<string> files, string? skeleton = null, string? metadata = null)
    {
        var list = files.ToList();
        var textures = new Dictionary<(string, int), string>();
        foreach (string file in list.Where(file => file.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
            if (TextureName.Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } match)
                textures.TryAdd((match.Groups["slot"].Value.ToLowerInvariant(), int.Parse(match.Groups["index"].Value)), file);
        var components = new List<Gta6SourceComponent>();
        foreach (string file in list.Where(file => file.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)))
            if (DrawableName.Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } match)
            {
                string slot = match.Groups["slot"].Value.ToLowerInvariant();
                int index = int.Parse(match.Groups["index"].Value);
                components.Add(new Gta6SourceComponent(slot, index, file, textures.GetValueOrDefault((slot, index))));
            }
        return new Gta6PedSource(name, skeleton, metadata,
            [.. components.OrderBy(component => SlotOrder(component.Slot)).ThenBy(component => component.Index)]);
    }

    /// <summary>
    /// Reads a GTA V ped from a folder (its <c>.ydd</c> and <c>.ytd</c> files, in it or in one sub-folder, and a <c>.yft</c>
    /// and <c>.ymt</c> beside them), or from a single <c>.ydd</c> component file.
    /// </summary>
    public static Gta6PedSource Scan(string path)
    {
        if (File.Exists(path))
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var siblings = Directory.EnumerateFiles(folder, "*.ytd").Append(path);
            return FromFiles(Path.GetFileNameWithoutExtension(path), siblings, FindFile(folder, ".yft"), FindFile(folder, ".ymt"));
        }
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"{path} is neither a GTA V ped folder nor a component file.");
        var files = Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)).ToList();
        string? skeleton = FindFile(path, ".yft"), metadata = FindFile(path, ".ymt");
        string name = skeleton != null ? Path.GetFileNameWithoutExtension(skeleton) : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return FromFiles(name, files, skeleton, metadata);
    }

    static int SlotOrder(string slot)
    {
        for (int i = 0; i < Slots.Count; i++)
            if (Slots[i] == slot)
                return i;
        return Slots.Count;
    }

    static string? FindFile(string folder, string extension) =>
        Directory.EnumerateFiles(folder, "*" + extension, SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    /// <summary>The lowest-numbered component of a slot (a ped's default), or null.</summary>
    public Gta6SourceComponent? First(string slot) => Components.FirstOrDefault(component => component.Slot == slot);
}

/// <summary>A part of the GTA VI ped an import can change: a drawable of a <c>metapeds_*</c> archive with its variants.</summary>
/// <param name="Archive">The archive under <c>packs/base/models</c>, without extension (<c>metapeds_t</c>).</param>
/// <param name="Name">The drawable the target's kits name (<c>tshirtcrewneck_mr1_035_slim_cc_tu_short_full</c>).</param>
/// <param name="Entries">Every entry the part takes (its <c>+hi</c> and <c>+lo</c> levels, its cut-away and alternate
/// variants), as entry names with extension.</param>
public sealed record Gta6TargetPart(string Archive, string Name, Gta6ImportKind Kind, IReadOnlyList<string> Entries);

/// <summary>A groom of the target's (or the donor that replaces it): its drawable and the hair setups that give its strands.</summary>
public sealed record Gta6TargetGroom(string Archive, string Name, Gta6ImportKind Kind, IReadOnlyList<ulong> Setups);

/// <summary>
/// What an import can change on a GTA VI ped, as read from the game: the parts its outfits wear by kind, its head, skin and
/// grooms.
/// </summary>
public sealed class Gta6PedTarget
{
    public required string Model { get; init; }
    public required IReadOnlyList<Gta6TargetPart> Parts { get; init; }
    /// <summary>The shaped head (<c>player_story000_01_head_mr1_cau_000_m</c>) and its archive; null when the target has none.</summary>
    public Gta6TargetHead? Head { get; init; }
    /// <summary>The target's hand and feet skin albedos (as its kit file names them), which a skin tone row swaps.</summary>
    public IReadOnlyList<ulong> SkinAlbedos { get; init; } = [];
    public IReadOnlyList<Gta6TargetGroom> Grooms { get; init; } = [];
    /// <summary>The short groom hair rows give, and the stubble beard rows give; null when the game has none.</summary>
    public Gta6TargetGroom? HairDonor { get; init; }
    public Gta6TargetGroom? BeardDonor { get; init; }
}

/// <summary>The target's head: its three meshes, its eyes, facial identities and the textures its kits give.</summary>
public sealed record Gta6TargetHead(string Archive, string Name, ulong FaceTexture, ulong EyeTexture)
{
    public IReadOnlyList<string> MeshEntries => [Name + ".zdd", Name + "+hi.zdd", Name + "+lo.zdd"];
    public IReadOnlyList<string> IdentityEntries => [Name + ".zfid", Name + "_lod.zfid", Name + "_lod2.zfid", Name + "_lod3.zfid"];
    // The player heads are named "..._m" and the eyes "..._m_eyes+hi"; cutscene heads are named "..._m_full" and the eyes
    // "..._m_eyes_full+hi", with "_eyes" inserted before "_full".
    public string EyesEntry => Name.EndsWith("_full", StringComparison.Ordinal)
        ? Name[..^"_full".Length] + "_eyes_full+hi.zdd"
        : Name + "_eyes+hi.zdd";
}

/// <summary>One row of an import plan: what the source gives and which entries of the target it replaces.</summary>
public sealed class Gta6ImportRow
{
    public required Gta6ImportKind Kind { get; init; }
    /// <summary>The source component (<c>uppr_000_u</c>), or what the row takes from the source (its skin colour ...).</summary>
    public required string Source { get; init; }
    /// <summary>The target part, groom or texture, as shown.</summary>
    public required string Target { get; init; }
    public Gta6SourceComponent? Component { get; init; }
    public Gta6TargetPart? Part { get; init; }
    public Gta6TargetGroom? Groom { get; init; }
    /// <summary>Whether the row is carried out; the plan sets it, the user may change it.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Why a row starts disabled, or what it will do, for the preview.</summary>
    public string Note { get; init; } = "";
}

/// <summary>
/// Maps a GTA V ped's components onto a GTA VI ped: the upper body onto every top its outfits wear, the lower body onto
/// trousers and shorts, the feet onto shoes and boots, the head onto its head, the hands onto its skin tone, and its hair
/// and beard onto the shortest grooms (GTA VI grooms are strands, which GTA V hair cards cannot become).
/// </summary>
public static class Gta6PedImportPlan
{
    // Garment kinds by the first word of a part's name (after the player and cutscene prefixes).
    static readonly (string Prefix, Gta6ImportKind Kind)[] GarmentWords =
    [
        ("tshirt", Gta6ImportKind.Top), ("shirt", Gta6ImportKind.Top), ("tanktop", Gta6ImportKind.Top), ("polo", Gta6ImportKind.Top),
        ("henley", Gta6ImportKind.Top), ("longsleeve", Gta6ImportKind.Top), ("undershirt", Gta6ImportKind.Top), ("jersey", Gta6ImportKind.Top),
        ("sweater", Gta6ImportKind.Top), ("sweatshirt", Gta6ImportKind.Top), ("blouse", Gta6ImportKind.Top), ("top", Gta6ImportKind.Top),
        ("hoodie", Gta6ImportKind.OuterTop), ("jacket", Gta6ImportKind.OuterTop), ("coat", Gta6ImportKind.OuterTop),
        ("vest", Gta6ImportKind.OuterTop), ("cardigan", Gta6ImportKind.OuterTop), ("blazer", Gta6ImportKind.OuterTop),
        ("pants", Gta6ImportKind.Bottom), ("jeans", Gta6ImportKind.Bottom), ("shorts", Gta6ImportKind.Bottom), ("trousers", Gta6ImportKind.Bottom),
        ("joggers", Gta6ImportKind.Bottom), ("sweatpants", Gta6ImportKind.Bottom), ("chinos", Gta6ImportKind.Bottom), ("overalls", Gta6ImportKind.Bottom),
        ("shoes", Gta6ImportKind.Shoes), ("boots", Gta6ImportKind.Shoes), ("sneakers", Gta6ImportKind.Shoes), ("sandals", Gta6ImportKind.Shoes),
        ("loafers", Gta6ImportKind.Shoes), ("slippers", Gta6ImportKind.Shoes), ("flipflops", Gta6ImportKind.Shoes), ("trainers", Gta6ImportKind.Shoes),
    ];

    static readonly string[] Prefixes = ["player_story000_01_", "player_story000_00_", "cs_"];

    /// <summary>A part name without the player's or a cutscene character's prefix (<c>cs_jason_</c>).</summary>
    public static string Stem(string part)
    {
        string name = part.ToLowerInvariant();
        foreach (string prefix in Prefixes)
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                // A cutscene part names its character after the prefix: cs_jason_hairflow_...
                if (prefix == "cs_" && name.IndexOf('_') is int at and > 0)
                    name = name[(at + 1)..];
                break;
            }
        return name;
    }

    /// <summary>The kind of a GTA VI part, from its name; null for parts an import leaves alone.</summary>
    public static Gta6ImportKind? KindOf(string part)
    {
        string stem = Stem(part);
        if (stem.StartsWith("hairnet", StringComparison.Ordinal))
            return null;
        if (stem.StartsWith("hair", StringComparison.Ordinal))
            return Gta6ImportKind.Hair;
        if (stem.StartsWith("beard", StringComparison.Ordinal))
            return Gta6ImportKind.Beard;
        // Body armour and holsters sit over tops but are not garments to replace.
        if (stem.StartsWith("armor", StringComparison.Ordinal) || stem.StartsWith("holster", StringComparison.Ordinal))
            return null;
        foreach (var (prefix, kind) in GarmentWords)
            if (stem.StartsWith(prefix, StringComparison.Ordinal))
                return kind;
        return null;
    }

    /// <summary>The GTA V component slot a kind of row takes its part from.</summary>
    public static string? SlotOf(Gta6ImportKind kind) => kind switch
    {
        Gta6ImportKind.Top or Gta6ImportKind.OuterTop => "uppr",
        Gta6ImportKind.Bottom => "lowr",
        Gta6ImportKind.Shoes => "feet",
        Gta6ImportKind.Head => "head",
        Gta6ImportKind.Skin => "hand",
        Gta6ImportKind.Hair => "hair",
        Gta6ImportKind.Beard => "berd",
        _ => null,
    };

    /// <summary>
    /// The plan for importing a source onto a target: one row per target part, groom or texture the source has something
    /// for, in a fixed order (garments, head, skin, eyes, grooms). Outer layers (jackets, vests) start disabled; grooms are
    /// replaced by the target's shortest groom of their kind; the eyes row starts enabled only for the darker skin tones.
    /// </summary>
    public static IReadOnlyList<Gta6ImportRow> Build(Gta6PedSource source, Gta6PedTarget target, int? skinTone = null)
    {
        var rows = new List<Gta6ImportRow>();
        // GTA V's upper body: uppr on story peds, jbib (the top) on multiplayer ones.
        var upper = source.First("uppr") ?? source.First("jbib");
        foreach (var part in target.Parts.OrderBy(part => part.Kind).ThenBy(part => part.Name, StringComparer.Ordinal))
        {
            var component = part.Kind is Gta6ImportKind.Top or Gta6ImportKind.OuterTop ? upper : SlotOf(part.Kind) is { } slot ? source.First(slot) : null;
            if (component == null)
                continue;
            rows.Add(new Gta6ImportRow
            {
                Kind = part.Kind,
                Source = component.Name,
                Target = $"{part.Archive}/{part.Name} ({part.Entries.Count} entries)",
                Component = component,
                Part = part,
                Enabled = part.Kind != Gta6ImportKind.OuterTop,
                Note = part.Kind == Gta6ImportKind.OuterTop ? "An outer layer: replace it only to wear the source's top over everything." : "",
            });
        }
        if (source.First("head") is { } head && target.Head is { } targetHead)
            rows.Add(new Gta6ImportRow
            {
                Kind = Gta6ImportKind.Head,
                Source = head.Name,
                Target = $"{targetHead.Archive}/{targetHead.Name} (3 meshes, 4 facial identities, face texture 0x{targetHead.FaceTexture:X16})",
                Component = head,
                Note = head.TexturePath == null ? "The source head has no diffuse texture: the shape only." : "",
            });
        var skinSource = source.First("hand") ?? source.First("head");
        if (skinSource != null && target.SkinAlbedos.Count > 0)
            rows.Add(new Gta6ImportRow
            {
                Kind = Gta6ImportKind.Skin,
                Source = $"{skinSource.Name} skin colour",
                Target = $"{target.Model} hand and feet skin ({target.SkinAlbedos.Count} albedos)",
                Component = skinSource,
                Enabled = skinSource.TexturePath != null,
                Note = skinSource.TexturePath == null ? "The source has no skin texture to take the colour from." : "",
            });
        if (target.Head is { EyeTexture: not 0 } eyes)
            rows.Add(new Gta6ImportRow
            {
                Kind = Gta6ImportKind.Eyes,
                Source = "dark brown iris",
                Target = $"{eyes.Name}_eyes texture 0x{eyes.EyeTexture:X16}",
                Enabled = skinTone is >= 2,
                Note = skinTone is >= 2 ? "" : "Off unless the source's skin is dark: GTA V keeps eye colour in a texture this import does not read.",
            });
        foreach (var groom in target.Grooms.OrderBy(groom => groom.Kind).ThenBy(groom => groom.Name, StringComparer.Ordinal))
        {
            var donor = groom.Kind == Gta6ImportKind.Hair ? target.HairDonor : target.BeardDonor;
            if (donor == null || donor.Name == groom.Name)
                continue;
            var component = source.First(groom.Kind == Gta6ImportKind.Hair ? "hair" : "berd");
            rows.Add(new Gta6ImportRow
            {
                Kind = groom.Kind,
                Source = $"{component?.Name ?? "(none)"} -> {donor.Name}",
                Target = $"{groom.Archive}/{groom.Name} ({groom.Setups.Count} hair setups)",
                Component = component,
                Groom = groom,
                Note = "GTA VI hair is strands: the groom takes the shortest groom's strands in place.",
            });
        }
        return rows;
    }
}
