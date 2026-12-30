using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using OpenSix.Core.Packages;

namespace OpenSix.Core.Formats.Gta6.Packages;

/// <summary>
/// One thing a package installs. Its <c>type</c> in <c>package.json</c> picks the record (<see cref="Types"/>); file fields
/// are paths inside the package, normally under <c>content/</c>.
/// </summary>
[JsonConverter(typeof(Gta6ModPackageItemConverter))]
public abstract record Gta6ModPackageItem
{
    /// <summary>Every item type by its <c>type</c> name, in the order a package installs them.</summary>
    public static readonly IReadOnlyList<(string Name, Type Type)> Types =
    [
        ("ped", typeof(Gta6PackagePedItem)),
        ("vehicle", typeof(Gta6PackageVehicleItem)),
        ("prop", typeof(Gta6PackagePropItem)),
        ("weapon", typeof(Gta6PackageWeaponItem)),
        ("animation", typeof(Gta6PackageAnimationItem)),
        ("particles", typeof(Gta6PackageParticlesItem)),
        ("asset", typeof(Gta6PackageAssetItem)),
        ("sounds", typeof(Gta6PackageSoundsItem)),
        ("replace", typeof(Gta6PackageReplaceItem)),
        ("texture", typeof(Gta6PackageTextureItem)),
        ("asi", typeof(Gta6PackageAsiItem)),
    ];

    /// <summary>The item's <c>type</c> name.</summary>
    [JsonIgnore]
    public string Type => Types.First(t => t.Type == GetType()).Name;

    /// <summary>The package files the item uses.</summary>
    public abstract IEnumerable<string> PackageFiles();

    /// <summary>What is wrong with the item's own fields, in words (empty when nothing is).</summary>
    public abstract IEnumerable<string> Problems();

    /// <summary>The item in a few words, for people ("vehicle content/kim4.o6veh").</summary>
    public abstract string Describe();

    private protected static IEnumerable<string> Required(string field, string? value) =>
        string.IsNullOrWhiteSpace(value) ? [$"{field} is missing"] : [];

    private protected static IEnumerable<string> FileProblems(string field, string? file, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(file))
            return [$"{field} is missing"];
        if (!ZipSafety.IsSafeName(file))
            return [$"{field} \"{file}\" is not a plain path inside the package"];
        if (extensions.Length > 0 && !extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            return [$"{field} \"{file}\" is not a {string.Join(" or ", extensions)} file"];
        return [];
    }
}

/// <summary>An addon ped, or clothes: a model pack (<c>.o6ped</c>) the model porter or the clothing porter built.</summary>
/// <param name="Clothes">Whether it is clothes, for people: the pack itself says so to the installer, and an OpenSix from before this field installs them too.</param>
public sealed record Gta6PackagePedItem(string File, bool? Clothes = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];
    public override IEnumerable<string> Problems() => FileProblems("file", File, ".o6ped");
    public override string Describe() => $"{(Clothes == true ? "clothes" : "ped")} {File}";
}

/// <summary>An addon vehicle: a vehicle pack (<c>.o6veh</c>) the vehicle porter built.</summary>
/// <param name="DonorRedirect">Whether the donor's bodies are redirected to the addon's too (null keeps the mods folder's choice).</param>
public sealed record Gta6PackageVehicleItem(string File, bool? DonorRedirect = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];
    public override IEnumerable<string> Problems() => FileProblems("file", File, ".o6veh");
    public override string Describe() => $"vehicle {File}";
}

/// <summary>Addon props, or ones shown instead of the game's: a prop pack (<see cref="Gta6ObjectPack"/>) the object porter made.</summary>
public sealed record Gta6PackagePropItem(string File) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];
    public override IEnumerable<string> Problems() => FileProblems("file", File, Gta6ObjectPack.Extension);
    public override string Describe() => $"props {File}";
}

/// <summary>Addon weapons: a weapon pack (<see cref="Gta6WeaponPack"/>) the weapon porter made.</summary>
public sealed record Gta6PackageWeaponItem(string File) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];
    public override IEnumerable<string> Problems() => FileProblems("file", File, Gta6WeaponPack.Extension);
    public override string Describe() => $"weapon {File}";
}

/// <summary>A clip of an addon animation dictionary and its label in the in-game menu.</summary>
public sealed record Gta6PackageClip(string Clip, string Label);

/// <summary>
/// An addon animation dictionary, built (<c>.zcd</c>, as <c>import-anim --out</c> writes it) with its page flags, added to
/// <c>anim.rpf</c> with its clips listed in the in-game menu. <paramref name="Archive"/> names the nested clip archive to add
/// it to (null: the one the importer picks). <paramref name="Scene"/> is the scene file (<see cref="Gta6SceneFile"/>) with which the
/// in-game console plays the clips together (null: each is played alone); an OpenSix from before scenes leaves it out.
/// </summary>
public sealed record Gta6PackageAnimationItem(string Dictionary, string File, ulong Flags, IReadOnlyList<Gta6PackageClip>? Clips = null,
    string? Archive = null, string? Scene = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => Scene == null ? [File] : [File, Scene];

    public override IEnumerable<string> Problems()
    {
        foreach (string problem in Required("dictionary", Dictionary).Concat(FileProblems("file", File)).Concat(Scene == null ? [] : FileProblems("scene", Scene, ".txt")))
            yield return problem;
        if (!string.IsNullOrEmpty(Dictionary) && Gta6AnimationImporter.ClipName(Dictionary) != Dictionary)
            yield return $"dictionary \"{Dictionary}\" must be lower case letters, digits and underscores";
        if (Flags == 0)
            yield return "flags (the dictionary's page flags) are missing";
        foreach (var clip in Clips ?? [])
            if (string.IsNullOrWhiteSpace(clip.Clip) || string.IsNullOrWhiteSpace(clip.Label))
                yield return "a clip has no name or no label";
    }

    public override string Describe() => $"animation dictionary {Dictionary} ({Clips?.Count ?? 0} clips{(Scene == null ? "" : ", played together as a scene")})";
}

/// <summary>
/// An addon particle dictionary (<c>.zpt</c>, as <c>particle-make --out</c> writes it) with its page flags, added to
/// <c>data.rpf</c> with its effects listed in the in-game menu as <paramref name="Label"/> (null: the dictionary's name).
/// </summary>
public sealed record Gta6PackageParticlesItem(string Dictionary, string File, ulong Flags, string? Label = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];

    public override IEnumerable<string> Problems()
    {
        foreach (string problem in Required("dictionary", Dictionary).Concat(FileProblems("file", File, ".zpt")))
            yield return problem;
        if (!string.IsNullOrEmpty(Dictionary) && !Gta6ParticleAddon.IsName(Dictionary))
            yield return $"dictionary \"{Dictionary}\" must be up to 64 lower case letters, digits and underscores";
        if (Flags == 0)
            yield return "flags (the dictionary's page flags) are missing";
    }

    public override string Describe() => $"particle effects {Dictionary}";
}

/// <summary>
/// Props, particle effects or sounds staged from an asset-stage manifest (<see cref="Gta6AssetAddons.Stage"/>). Part of the
/// format, but installing it needs a newer OpenSix: this one refuses it.
/// </summary>
public sealed record Gta6PackageAssetItem(string Manifest, IReadOnlyList<string>? Files = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [Manifest, .. Files ?? []];
    public override IEnumerable<string> Problems() => FileProblems("manifest", Manifest, ".json").Concat((Files ?? []).SelectMany(file => FileProblems("files", file)));
    public override string Describe() => $"assets of {Manifest}";
}

/// <summary>
/// Addon sound banks with the sound module that names them. Part of the format, but installing it needs a newer OpenSix:
/// this one refuses it.
/// </summary>
public sealed record Gta6PackageSoundsItem(IReadOnlyList<string> Banks, string SoundModule, string Donor, string? Category = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [.. Banks ?? [], SoundModule];

    public override IEnumerable<string> Problems() =>
        (Banks is { Count: > 0 } ? Banks.SelectMany(bank => FileProblems("banks", bank, ".awc")) : ["banks are missing"])
            .Concat(FileProblems("soundModule", SoundModule, ".rel")).Concat(Required("donor", Donor));

    public override string Describe() => $"{Banks?.Count ?? 0} sound bank(s)";
}

/// <summary>
/// A replacement of a file of one of the game's archives. <paramref name="Archive"/>
/// is the archive file relative to the game folder (<c>data.rpf</c>); <paramref name="Path"/> the entry inside it, through
/// nested archives (<c>models/weapons.rpf/w_me_baton_01.zft</c>), where a part the name lists don't know is written
/// <c>0x&lt;name hash&gt;</c>. A resource of another size than the entry's keeps its graphics section unless
/// <paramref name="Flags"/> gives its page flags.
/// </summary>
public sealed record Gta6PackageReplaceItem(string Archive, string Path, string File, ulong? Flags = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];

    public override IEnumerable<string> Problems()
    {
        foreach (string problem in FileProblems("archive", Archive, ".rpf").Concat(Required("path", Path)).Concat(FileProblems("file", File)))
            yield return problem;
        if (!string.IsNullOrEmpty(Archive) && (Archive.Contains('/') || Archive.Contains('\\')))
            yield return $"archive \"{Archive}\" must be one of the game folder's own archives (data.rpf, packs.rpf...)";
        if (!string.IsNullOrEmpty(Path) && (Path.Contains('\\') || !ZipSafety.IsSafeName(Path)))
            yield return $"path \"{Path}\" must be a path inside the archive with forward slashes";
    }

    public override string Describe() => $"replacement of {Archive}/{Path}";
}

/// <summary>
/// A texture of a texture database (<paramref name="Pack"/>, <c>data/ttdb/...ttpf</c> relative to the game folder) given new
/// pixels from an image (<paramref name="File"/>, PNG, DDS or TGA, the texture's size).
/// <paramref name="Texture"/> is the texture's name or <c>0x&lt;name hash&gt;</c>.
/// </summary>
public sealed record Gta6PackageTextureItem(string Pack, string Texture, string File) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File];

    public override IEnumerable<string> Problems() =>
        FileProblems("pack", Pack, ".ttpf").Concat(Required("texture", Texture)).Concat(FileProblems("file", File, ".png", ".dds", ".tga"));

    public override string Describe() => $"texture {Texture} of {Pack}";

    /// <summary>The texture's name hash.</summary>
    public ulong Hash() => Texture.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? ulong.Parse(Texture[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture)
        : Gta6TextureDatabase.NameHash(Texture);
}

/// <summary>
/// An ASI plugin the runner plugin loads, copied into <c>&lt;game&gt;\asi</c> with its <paramref name="Extras"/> (its .ini and
/// such), each under its own file name.
/// </summary>
public sealed record Gta6PackageAsiItem(string File, IReadOnlyList<string>? Extras = null) : Gta6ModPackageItem
{
    public override IEnumerable<string> PackageFiles() => [File, .. Extras ?? []];

    public override IEnumerable<string> Problems() =>
        FileProblems("file", File, ".asi").Concat((Extras ?? []).SelectMany(extra => FileProblems("extras", extra)));

    public override string Describe() => $"ASI plugin {System.IO.Path.GetFileName(File)}";
}

/// <summary>
/// A package's <c>package.json</c>: who made it, which version it is, and its items. <see cref="Id"/> stays the same across a
/// package's versions, so installing a newer one replaces the older.
/// </summary>
public sealed class Gta6ModPackageManifest
{
    public const int CurrentFormat = 1;
    public const string GameId = "gta6";

    public int Format { get; set; } = CurrentFormat;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string? AuthorLink { get; set; }
    public string? Description { get; set; }
    public string Game { get; set; } = GameId;
    /// <summary>The game version the package was made for (MicrosoftGame.Config's identity version); a different one is warned about.</summary>
    public string? GameBuild { get; set; }
    /// <summary>The oldest OpenSix that installs it, for people.</summary>
    public string? MinOpenSix { get; set; }
    /// <summary>The oldest mod loader it works with (<see cref="Gta6LoaderNeeds"/>), which <see cref="Gta6ModPackageWriter"/> notes; its author may ask for a newer one.</summary>
    public string? MinModLoader { get; set; }
    public List<Gta6ModPackageItem> Items { get; set; } = [];

    /// <summary>
    /// What is wrong with the manifest, in words (empty when nothing is). With <paramref name="hasFile"/>, every file an item
    /// names must be in the package too.
    /// </summary>
    public IReadOnlyList<string> Validate(Func<string, bool>? hasFile = null)
    {
        var problems = new List<string>();
        if (Format > CurrentFormat)
            problems.Add($"The package is format {Format}; this OpenSix reads format {CurrentFormat}.");
        if (!Guid.TryParseExact(Id, "D", out _))
            problems.Add("id must be a GUID (xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx), the same for every version of the package.");
        foreach (var (field, value) in new[] { ("name", Name), ("version", Version), ("author", Author) })
            if (string.IsNullOrWhiteSpace(value))
                problems.Add($"{field} is missing.");
        if (!string.Equals(Game, GameId, StringComparison.OrdinalIgnoreCase))
            problems.Add($"game is \"{Game}\"; .o6mod packages are for \"{GameId}\".");
        if (!string.IsNullOrWhiteSpace(MinModLoader) && Gta6LoaderNeeds.Read(MinModLoader) == null)
            problems.Add($"minModLoader is \"{MinModLoader}\", not a version ({ModsFolder.LoaderVersion}).");
        if (Items.Count == 0)
            problems.Add("The package has no items.");
        for (int i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            foreach (string problem in item.Problems())
                problems.Add($"Item {i + 1} ({item.Type}): {problem}.");
            if (hasFile != null)
                foreach (string file in item.PackageFiles().Where(file => !string.IsNullOrWhiteSpace(file) && !hasFile(file)))
                    problems.Add($"Item {i + 1} ({item.Type}): the package has no {file}.");
        }
        foreach (var name in Items.OfType<Gta6PackageAsiItem>().SelectMany(item => item.PackageFiles()).Select(Path.GetFileName)
                     .GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            problems.Add($"Two ASI files are named {name.Key}.");
        foreach (var dictionary in Items.OfType<Gta6PackageAnimationItem>().GroupBy(item => item.Dictionary).Where(group => group.Count() > 1))
            problems.Add($"Two animation items add {dictionary.Key}.");
        foreach (var dictionary in Items.OfType<Gta6PackageParticlesItem>().GroupBy(item => item.Dictionary).Where(group => group.Count() > 1))
            problems.Add($"Two particles items add {dictionary.Key}.");
        return problems;
    }
}

/// <summary>Reads and writes an item as its record with a <c>type</c> field naming it.</summary>
sealed class Gta6ModPackageItemConverter : JsonConverter<Gta6ModPackageItem>
{
    public override Gta6ModPackageItem Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        string? name = document.RootElement.ValueKind == JsonValueKind.Object && TryType(document.RootElement, out var type) ? type : null;
        var known = Gta6ModPackageItem.Types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (known.Type == null)
            throw new JsonException($"Unknown item type \"{name}\".");
        return (Gta6ModPackageItem)(document.RootElement.Deserialize(known.Type, options)
            ?? throw new JsonException($"An empty {name} item."));
    }

    public override void Write(Utf8JsonWriter writer, Gta6ModPackageItem value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", value.Type);
        foreach (var property in JsonSerializer.SerializeToElement(value, value.GetType(), options).EnumerateObject())
            if (property.Value.ValueKind != JsonValueKind.Null)
                property.WriteTo(writer);
        writer.WriteEndObject();
    }

    /// <summary>The <c>type</c> field of an item (any case).</summary>
    public static bool TryType(JsonElement item, out string? type)
    {
        type = item.EnumerateObject().FirstOrDefault(p => p.Name.Equals("type", StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } value
            ? value.GetString() : null;
        return type != null;
    }
}
