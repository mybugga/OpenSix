using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An installed addon object.</summary>
public sealed class Gta6ObjectAddon
{
    /// <summary>Its model's name.</summary>
    public string Name { get; set; } = "";
    /// <summary>The game's prop it is shown instead of, when it replaces one.</summary>
    public string? Replaces { get; set; }
    /// <summary>The mod file or folder it comes from.</summary>
    public string Source { get; set; } = "";
    /// <summary>Its built drawable's page flags.</summary>
    public ulong Flags { get; set; }
    public float[] Minimum { get; set; } = new float[3];
    public float[] Maximum { get; set; } = new float[3];
    public float DrawDistance { get; set; }
    /// <summary>It falls and is pushed; otherwise it stays where it is put.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Movable { get; set; }

    /// <summary>The name it is spawned by: the replaced prop's, which keeps its archetypes.</summary>
    internal string SpawnName => Replaces ?? Name;

    internal Gta6PropModel Model => new(Name, new Vector3(Minimum), new Vector3(Maximum), DrawDistance, Movable);
}

/// <summary>The installed addon objects (<see cref="Gta6ModsPaths.ObjectState"/>).</summary>
public sealed class Gta6ObjectAddonState
{
    public List<Gta6ObjectAddon> Objects { get; set; } = [];
}

/// <summary>
/// Installs GTA V objects in GTA VI: each model is built as a prop drawable of its own (<see cref="Gta6ObjectModel"/>), kept
/// in the mods folder and added to one of the game's prop archives, with an archetype in that archive's metadata. One that
/// replaces a prop of the game is read instead of that prop's own model, wherever the game places it.
/// </summary>
public static partial class Gta6ObjectPort
{
    // The stock props the addon objects are added next to: their metadata's chunk list has room for more, and the donor
    // is a plain drawable without extensions.
    const string Archive = "levels/americas/props/furniture/am_chairs", Donor = "mint_ferry_lounge_seating_01";
    /// <summary>The game's archive that installed objects change.</summary>
    public const string Levels = "levels.rpf";
    const string Props = "levels/americas/props/", Metadata = "_metadata";
    internal const string Owner = "objects";
    const string ReplacementSuffix = "_o6", AddonSuffix = "_addon";
    const int NamesTried = 4;
    // The manifest section whose additions the plugin finds by name.
    const string NamedLookupSection = Gta6AssetAddons.Group;
    // A model is a system and a graphics section, a chunk each. Entries say where their data is in units of 16 bytes from their archive.
    const int Sections = 2, ModelMinimum = 0x30, ModelMaximum = 0x40;
    const long MostDistance = (uint.MaxValue - 0x1000_0000L) * 16;
    const float LeastSize = 0.01f, MostSize = 500;
    const float NoticedOutside = 0.25f, StandingWithin = 0.1f;
    const float LeastDrawDistance = 60, MostDrawDistance = 500, DrawDistancePerRadius = 25;

    // The shared effect and prop list is written so other entries stay as they are ("&" and not "\u0026").
    internal static readonly JsonSerializerOptions CatalogJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex ValidName();

    [GeneratedRegex("[^a-z0-9_]")]
    private static partial Regex NotInNames();

    /// <summary>The metres <c>--size</c> gives; null without it.</summary>
    public static float? Size(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float metres) && metres is >= LeastSize and <= MostSize ? metres
            : throw new ArgumentException($"--size is the longest side in metres, from {LeastSize.ToString(CultureInfo.InvariantCulture)} to {MostSize}, not '{text}'.");
    }

    public static Gta6ObjectAddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.ObjectState);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6ObjectAddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new() : new();
    }

    static void Save(string modsFolder, Gta6ObjectAddonState state)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.ObjectState);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    /// <summary>
    /// Installs the objects of <paramref name="source"/> (or only <paramref name="only"/>), a single one under
    /// <paramref name="name"/> if given, or instead of the game's prop <paramref name="replaces"/>. Textures the source lacks
    /// come from <paramref name="gtavFolder"/>, a GTA V installation, if given. Objects fall and are pushed if they do in GTA V, or all with
    /// <paramref name="movable"/>, which those without an archetype need. Without <paramref name="name"/> an object gets its model's, or one
    /// like it that is free (<see cref="NewNames"/>).
    /// With <paramref name="colours"/> every other colour a tint palette gives an object is installed too, as an object of its own.
    /// With <paramref name="buildOnly"/> the models are only made, in that folder; with <paramref name="pack"/> only a pack of them to
    /// share (<see cref="Gta6ObjectPack"/>), without the textures that are GTA V's own. A model file of another program is read with
    /// <paramref name="blender"/>, or the Blender that is found, its longest side made <paramref name="size"/> metres.
    /// </summary>
    public static IReadOnlyList<string> Install(string source, string gameFolder, string modsFolder, Rpf9Keys keys, GtaVKeys? gtavKeys = null,
        string? only = null, string? name = null, string? replaces = null, string? gtavFolder = null, bool movable = false, bool colours = false,
        string? buildOnly = null, Action<Gta6PortStage>? watch = null, string? pack = null, float? size = null, string? blender = null)
    {
        if (movable && replaces != null)
            throw new InvalidOperationException("A replaced prop moves or stays as the game's own does; --movable is for new objects.");
        if (colours && replaces != null)
            throw new InvalidOperationException("A replaced prop has one look; --colours is for new objects.");
        // Held for the whole run: every archive opened in it reads its names from here.
        var paths = Rpf9Names.Shared();
        bool installs = buildOnly == null && pack == null;
        var log = new List<string>();
        if (installs)
        {
            log.AddRange(Gta6ModsLayout.Prepare(modsFolder));
            Gta6ModsArchive.Need(modsFolder, Levels);
        }
        var state = pack == null ? Load(modsFolder) : new();
        replaces = replaces?.ToLowerInvariant();
        name = name?.ToLowerInvariant() ?? (replaces == null ? null : replaces + ReplacementSuffix);
        IReadOnlySet<string> Defined(IEnumerable<string> names) => GamesOwn(gameFolder, keys, names);
        if (name != null && replaces == null && Defined([name]).Count > 0)
            throw new InvalidOperationException($"The game has a prop {name}: give the object another name (--name), or replace the game's (--replace {name}).");
        var built = Convert(source, gameFolder, keys, gtavKeys, only, name, log, gtavFolder, replaces == null ? null : Floor(gameFolder, keys, replaces), colours,
            replaces == null ? movable ? true : null : false, Defined, watch, stockTextured: pack == null, size, blender);
        if (colours)
        {
            // The other colours' names are only known now.
            var taken = Defined(built.Select(b => b.Addon.Name));
            log.AddRange(taken.Order(StringComparer.Ordinal).Select(own => $"{own}: left out, the game has a prop of that name."));
            built = [.. built.Where(b => !taken.Contains(b.Addon.Name))];
        }
        foreach (var (addon, data) in built)
        {
            bool solid = HasSolidParts(data, addon.Flags);
            if (movable && !solid)
                throw new InvalidDataException($"{addon.Name} can't be movable: its collision is flat.");
            if (addon.Movable && !solid)
                log.Add($"{addon.Name} moves in GTA V but stays where it is put here: its collision is flat.");
            addon.Movable &= solid;
            addon.Replaces = replaces;
            state.Objects.RemoveAll(o => o.Name == addon.Name || (replaces != null && o.Replaces == replaces));
            state.Objects.Add(addon);
        }
        // Refused before anything in the mods folder changes.
        var places = Places(gameFolder, keys, state, log);
        if (pack != null)
        {
            Gta6ObjectPack.Write(pack, built);
            GC.KeepAlive(paths);
            return log;
        }
        Directory.CreateDirectory(Path.Combine(buildOnly ?? modsFolder, Gta6ModsPaths.ObjectModels));
        foreach (var (addon, data) in built)
            File.WriteAllBytes(ModelFile(buildOnly ?? modsFolder, addon.Name), data);
        if (installs)
            log.AddRange(Rebuild(gameFolder, modsFolder, keys, state, places));
        GC.KeepAlive(paths);
        return log;
    }

    /// <summary>Takes out the object <paramref name="name"/>, or every object of the mod file or folder of that name.</summary>
    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        var gone = state.Objects.Where(o => new[] { o.Name, o.Replaces, o.Source }.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (gone.Count == 0)
            throw new InvalidOperationException($"{name} is not an installed addon object, nor a mod with any.");
        return [.. log, .. Uninstall(gone, state, gameFolder, modsFolder, keys)];
    }

    static IReadOnlyList<string> Uninstall(List<Gta6ObjectAddon> gone, Gta6ObjectAddonState state, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        state.Objects.RemoveAll(gone.Contains);
        var log = Rebuild(gameFolder, modsFolder, keys, state, Places(gameFolder, keys, state, []));
        foreach (var addon in gone)
            File.Delete(ModelFile(modsFolder, addon.Name));
        return [.. log, .. gone.Select(addon => $"Removed {addon.Name}.")];
    }

    // Those of the names that are props of the game.
    static HashSet<string> GamesOwn(string gameFolder, Rpf9Keys keys, IEnumerable<string> names) =>
        Gta6ObjectDefinitions.Find(gameFolder, keys, names).SelectMany(d => d.Names).ToHashSet();

    // A moving object rests on its boxes, hulls and round parts: triangles have no volume, and the ground is triangles too.
    static bool HasSolidParts(byte[] data, ulong flags) =>
        Gta6DrawableFile.Load(data, flags, Gta6DrawableFile.DrawableKind).Drawables[0].Bound is { } bound &&
        bound.Children.Any(child => child.Bound.Type != CollisionBoundType.Bvh);

    internal static string ModelFile(string modsFolder, string name) => Path.Combine(modsFolder, Gta6ModsPaths.ObjectModels, name + ".zdr");

    /// <summary>
    /// Builds the objects of <paramref name="source"/> without installing them, their lowest point at <paramref name="floor"/> if given,
    /// with <paramref name="colours"/> each in every colour it has. They are made to move or not as <paramref name="moves"/> says, or as they
    /// do in GTA V. <paramref name="defined"/> tells which of some names the game has props of; null takes none to be.
    /// </summary>
    public static IReadOnlyList<(Gta6ObjectAddon Addon, byte[] Data)> Convert(string source, string gameFolder, Rpf9Keys keys, GtaVKeys? gtavKeys,
        string? only, string? name, List<string> log, string? gtavFolder = null, float? floor = null, bool colours = false, bool? moves = null,
        Func<IEnumerable<string>, IReadOnlySet<string>>? defined = null, Action<Gta6PortStage>? watch = null, bool stockTextured = true,
        float? size = null, string? blender = null)
    {
        if (name != null && !ValidName().IsMatch(name))
            throw new InvalidDataException($"'{name}' can't be a model's name (letters, digits and _ only); give another with --name.");
        var mod = new Gta6ObjectSource(source, gtavKeys, log, gtavFolder, stockTextured, size, blender);
        var models = mod.Models.Where(model => only == null || string.Equals(model, only, StringComparison.OrdinalIgnoreCase)).ToList();
        if (models.Count == 0)
            throw new InvalidDataException(only == null ? $"{Path.GetFileName(source)} has no .ydr or .yft model, nor another program's (.blend, .fbx, .glb, .obj...)." : $"{Path.GetFileName(source)} has no model {only}.");
        if (name != null && models.Count > 1)
            throw new InvalidOperationException($"{Path.GetFileName(source)} has {models.Count} models ({string.Join(", ", models)}); pick one with --object.");
        // Of all its models, so that one gets the same name whether it is ported alone or with the others.
        var names = name == null ? NewNames(mod.Models, defined ?? (_ => new HashSet<string>())) : new Dictionary<string, string> { [models[0]] = name };
        var donors = Gta6ObjectDonors.Load(gameFolder, keys);
        var told = watch == null ? null : new Gta6PortWatch(watch, log);
        var built = new List<(Gta6ObjectAddon, byte[])>();
        foreach (string model in models)
        {
            try
            {
                if (!names.TryGetValue(model, out string? own))
                    throw new InvalidDataException("the game has props of its name and of those like it; give another with --name");
                if (name == null && own != model.ToLowerInvariant())
                    log.Add($"{model}: named {own}, as {(own == Clean(model) ? "names have only letters, digits and _" : "its own name is taken")}.");
                if (moves == null && !mod.Describes(model))
                    log.Add($"{own}: {(mod.FromModelFiles ? "a model file doesn't say" : gtavFolder == null ? "the mod doesn't say" : "neither the mod nor GTA V says")} whether it moves, so it stays where it is put; --movable makes it fall and be pushed.");
                built.AddRange(Build(mod, model, own, Path.GetFileName(Path.TrimEndingDirectorySeparator(source)), donors, log, floor, colours, moves ?? mod.Moves(model), told));
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException && models.Count > 1)
            {
                log.Add($"{model}: not ported ({error.Message})");
            }
        }
        return built;
    }

    static string Clean(string model) => NotInNames().Replace(model.ToLowerInvariant(), "_");

    /// <summary>
    /// The name each of a mod's models gets: its own in small letters with _ for what names can't have, or, when another model has that
    /// or the game (<paramref name="defined"/>), the first free one of that name with _addon, _addon2 and so on. The same mod gets the
    /// same names every time. A model all of whose names are taken is left out.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> NewNames(IReadOnlyList<string> models, Func<IEnumerable<string>, IReadOnlySet<string>> defined)
    {
        static IEnumerable<string> Candidates(string model) =>
            Enumerable.Range(0, NamesTried).Select(n => Clean(model) + n switch { 0 => "", 1 => AddonSuffix, _ => AddonSuffix + n });
        var taken = defined(models.SelectMany(Candidates)).ToHashSet();
        var names = new Dictionary<string, string>();
        foreach (string model in models)
            if (Candidates(model).FirstOrDefault(taken.Add) is { } free)
                names[model] = free;
        return names;
    }

    // The object, then one for each other colour if wanted, named after the tint GTA V places it with.
    static List<(Gta6ObjectAddon, byte[])> Build(Gta6ObjectSource mod, string model, string name, string source, Gta6ObjectDonors donors, List<string> log,
        float? floor, bool colours, bool moves, Gta6PortWatch? watch)
    {
        var (drawable, bound) = mod.Load(model);
        Texture? Find(string texture) => mod.FindTexture(model, drawable.EmbeddedTextures, texture);
        var tints = Gta6ObjectTints.Distinct(drawable, Find);
        if (!colours)
        {
            if (tints.Count > 1 && floor == null)
                log.Add($"{name}: comes in {tints.Count} colours and gets the first; --colours adds the others.");
            tints = [0];
        }
        if (mod.NotCarriedOver(model, drawable) is { Count: > 0 } lost)
            log.Add($"{name}: not carried over from GTA V: {string.Join(", ", lost)}.");
        // What is said about the object goes for its other colours too.
        return [.. tints.Select(tint => BuildOne(tint == 0 ? name : $"{name}_tint{tint}", source, mod.DrawDistance(model), moves, log,
            own => Gta6ObjectModel.Build(own, drawable, bound, Find, donors, tint == 0 ? log : [], floor, tint, moves, watch), watch))];
    }

    static (Gta6ObjectAddon, byte[]) BuildOne(string name, string source, float? drawDistance, bool moves, List<string> log,
        Func<string, Gta6ObjectModel.Built> build, Gta6PortWatch? watch)
    {
        var built = build(name);
        var check = Gta6DrawableFile.Load(built.Data, built.Flags, Gta6DrawableFile.DrawableKind);
        if (check.Issues.Count > 0)
            throw new InvalidDataException($"the built model does not read back: {check.Issues[0]}");
        var model = check.Drawables[0].Model;
        watch?.Try(name, () => watch.Finished(name, model.Lods.Where(lod => lod.Count > 0).Select(lod => (model, (IReadOnlyList<DrawableGeometry>)lod))));
        float radius = Vector3.Distance(built.Minimum, built.Maximum) / 2;
        var addon = new Gta6ObjectAddon
        {
            Name = name, Source = source, Flags = built.Flags, Movable = moves,
            Minimum = [built.Minimum.X, built.Minimum.Y, built.Minimum.Z], Maximum = [built.Maximum.X, built.Maximum.Y, built.Maximum.Z],
            DrawDistance = Math.Clamp(Math.Max(drawDistance ?? 0, radius * DrawDistancePerRadius), LeastDrawDistance, MostDrawDistance),
        };
        log.Add($"{name}: {built.Triangles:N0} triangles, {built.Data.Length / 1024.0 / 1024:F1} MB.");
        return (addon, built.Data);
    }

    // Adds every installed object to levels.rpf anew, and lists them for the menu.
    static List<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6ObjectAddonState state,
        IReadOnlyList<(Gta6ObjectAddon Addon, string Archive)> places)
    {
        var log = new List<string>();
        var before = Load(modsFolder).Objects.Select(o => o.SpawnName).ToHashSet();
        string levels = Gta6ModsArchive.Ready(gameFolder, modsFolder, Levels, keys);
        using (var rewind = Gta6ModsRewind.Begin(modsFolder, keys, levels, owner => owner == Owner))
        {
            var lines = new List<string>();
            if (state.Objects.Where(o => o.Replaces == null).Select(o => o.Model).ToList() is { Count: > 0 } added)
            {
                var (data, flags) = Describe(gameFolder, keys, added);
                lines.Add(Gta6AddonParts.RedirectEntry(levels, keys, Archive + Metadata, FindMetadata, data, flags, Gta6AssetAddons.ArchetypeKind).Redirect.ToLine());
            }
            byte[] ModelOf(Gta6ObjectAddon addon) => File.ReadAllBytes(ModelFile(modsFolder, addon.Name));
            Gta6AddonParts.EntryHost? host = null;
            // New models are packed several at once, which nearly all of the time goes into; a stock object's new one is packed for its entry.
            SharedWork.Run(() =>
            {
                var packed = places.AsParallel().AsOrdered().Select(place => place.Addon.Replaces == null ? Gta6AddonParts.Chain(ModelOf(place.Addon), place.Addon.Flags) : default);
                foreach (var ((addon, archive), chain) in places.Zip(packed))
                    lines.Add(addon.Replaces == null
                        ? (host ??= new(levels, keys, archive, FindTemplate)).Add(addon.Name, chain, addon.Flags, Gta6DrawableFile.DrawableKind).ToLine()
                        : Gta6AddonParts.RedirectEntry(levels, keys, archive, a => FindModel(a, addon.Replaces), ModelOf(addon), addon.Flags, Gta6DrawableFile.DrawableKind).Redirect.ToLine());
            });
            if (lines.Count > 0)
                Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.AssetAddons, Owner, [new Rpf9ManifestSection(NamedLookupSection, lines)]);
            else
                Rpf9Manifest.Remove(modsFolder, Owner);
            rewind.Finish();
        }
        Save(modsFolder, state);
        ListInMenu(modsFolder, state, before);
        foreach (var (_, owners) in Rpf9Manifest.Conflicts(modsFolder).Where(conflict => conflict.Owners.Contains(Owner)))
            log.Add($"Warning: {string.Join(" and ", owners)} change the same prop metadata; only {owners[^1]}'s is used.");
        log.AddRange(state.Objects.Select(o => o.Replaces == null ? $"{o.Name} installed." : $"{o.Name} installed instead of {o.Replaces}."));
        return log;
    }

    // The host archive's metadata with an archetype for each added model.
    static (byte[] Data, ulong Flags) Describe(string gameFolder, Rpf9Keys keys, IReadOnlyList<Gta6PropModel> added)
    {
        using var levels = Rpf9Archive.Open(Path.Combine(gameFolder, Levels), keys, Rpf9Names.Shared());
        using var metadata = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Archive + Metadata)));
        var entry = FindMetadata(metadata) ?? throw new InvalidDataException($"{Archive}{Metadata} has no archetypes.");
        return Gta6PropArchetype.Append(metadata.Extract(entry), entry.ResourceFlags!.Value, Donor, added);
    }

    static Rpf9Entry? FindMetadata(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.IsResource && e.Flags == Gta6AssetAddons.ArchetypeKind);

    static Rpf9Entry? FindModel(Rpf9Archive archive, string name) => archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(name));

    static Rpf9Entry? FindTemplate(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.IsResource && e.Flags == Gta6DrawableFile.DrawableKind)
        ?? archive.Entries.FirstOrDefault(e => e.IsResource && e.Flags == Gta6DrawableFile.FragmentKind);

    // The archive each object's model goes to. Throws when the game's prop can't be replaced.
    static List<(Gta6ObjectAddon Addon, string Archive)> Places(string gameFolder, Rpf9Keys keys, Gta6ObjectAddonState state, List<string> log)
    {
        var places = state.Objects.Where(o => o.Replaces == null).Select(o => (o, Archive)).ToList();
        var replacing = state.Objects.Where(o => o.Replaces != null).ToDictionary(o => Rpf9Names.Hash(o.Replaces!));
        if (replacing.Count == 0)
            return places;
        string file = Path.Combine(gameFolder, Levels);
        using var levels = Rpf9Archive.Open(file, keys, Rpf9Names.Shared());
        foreach (var (nested, archive, entry) in StockModels(levels))
            if (replacing.Remove(entry.NameHash!.Value, out var addon))
            {
                RequireReplaceable(archive, entry, addon, new FileInfo(file).Length - nested.Offset, log);
                places.Add((addon, WithoutExtension(nested.Path)));
            }
        return replacing.Count == 0 ? places : throw new InvalidOperationException($"The game has no prop {replacing.Values.First().Replaces} to replace.");
    }

    // The models of the game's prop archives, each with its archive, which is open until the next one's.
    static IEnumerable<(Rpf9Entry Nested, Rpf9Archive Archive, Rpf9Entry Model)> StockModels(Rpf9Archive levels)
    {
        var archives = levels.Entries.Where(e => e.IsArchive && e.Path.StartsWith(Props, StringComparison.OrdinalIgnoreCase)
            && !WithoutExtension(e.Path).EndsWith(Metadata, StringComparison.OrdinalIgnoreCase)).ToList();
        if (archives.Count == 0)
            throw new InvalidOperationException("Replacing a prop of the game needs the list of the game's names, which OpenSix builds when the game's folder is open in it.");
        foreach (var nested in archives)
        {
            using var archive = levels.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(e => e.IsResource && e.NameHash != null))
                yield return (nested, archive, entry);
        }
    }

    /// <summary>
    /// The height of the lowest point of the game's prop <paramref name="name"/> when it stands on its origin: a model shown instead
    /// has to stand there too, wherever its own origin is. Null for one that hangs or is mounted, and for one that isn't found.
    /// </summary>
    internal static float? Floor(string gameFolder, Rpf9Keys keys, string name)
    {
        using var levels = Rpf9Archive.Open(Path.Combine(gameFolder, Levels), keys, Rpf9Names.Shared());
        ulong hash = Rpf9Names.Hash(name);
        foreach (var (_, archive, entry) in StockModels(levels))
            if (entry.NameHash == hash && entry.Flags == Gta6DrawableFile.DrawableKind)
            {
                byte[] data = archive.Extract(entry);
                var stock = Gta6DrawableFile.Load(data, entry.ResourceFlags!.Value, Gta6DrawableFile.DrawableKind).Drawables[0];
                var finest = stock.Model.Lods.FirstOrDefault(level => level.Count > 0);
                // (Streamed parts of a mesh aren't in the model's file; its box has them.)
                float lowest = finest == null || stock.StreamedClusters.Count > 0 ? MemoryMarshal.Read<Vector3>(data.AsSpan(ModelMinimum)).Z
                    : finest.SelectMany(geometry => geometry.Positions()).Min(point => point.Z);
                return MathF.Abs(lowest) <= StandingWithin ? lowest : null;
            }
        return null;
    }

    static void RequireReplaceable(Rpf9Archive archive, Rpf9Entry stock, Gta6ObjectAddon addon, long distance, List<string> log)
    {
        if (stock.Flags != Gta6DrawableFile.DrawableKind)
            throw new NotSupportedException($"{addon.Replaces} can't be replaced: it is a prop that moves or breaks, which ported objects can't be yet.");
        if (archive.TablePlace(stock).Items.Length / 8 < Sections)
            throw new NotSupportedException($"{addon.Replaces} can't be replaced: its entry has no room for a model with textures.");
        if (distance > MostDistance)
            throw new NotSupportedException($"{addon.Replaces} can't be replaced: its archive is too far from the end of {Levels}.");
        // The game decides by its own archetypes' box whether the prop is in view.
        var model = archive.Extract(stock).AsSpan();
        var (minimum, maximum) = (MemoryMarshal.Read<Vector3>(model[ModelMinimum..]), MemoryMarshal.Read<Vector3>(model[ModelMaximum..]));
        float outside = Enumerable.Range(0, 3).Max(axis => Math.Max(minimum[axis] - addon.Minimum[axis], addon.Maximum[axis] - maximum[axis]));
        if (outside > NoticedOutside)
            log.Add($"{addon.Name} reaches {outside:F1} m past {addon.Replaces}'s own box: it may vanish at the edge of the view.");
    }

    static string WithoutExtension(string path) => path.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;

    // The in-game menu's list of addon props, which other tools' props share.
    static void ListInMenu(string modsFolder, Gta6ObjectAddonState state, HashSet<string> before)
    {
        string path = Path.Combine(modsFolder, Gta6ModsPaths.AssetCatalog);
        var catalog = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        var names = state.Objects.Select(o => o.SpawnName).ToHashSet();
        var props = new JsonArray();
        foreach (var prop in catalog["props"]?.AsArray() ?? [])
            if ((string?)prop?["name"] is { } name && !before.Contains(name) && !names.Contains(name))
                props.Add(prop.DeepClone());
        foreach (var addon in state.Objects)
            props.Add(new JsonObject { ["name"] = addon.SpawnName, ["label"] = Label(addon) });
        catalog["props"] = props;
        File.WriteAllText(path, catalog.ToJsonString(CatalogJson));
    }

    static string Label(Gta6ObjectAddon addon) => addon.Replaces == null ? addon.Name : $"{addon.Replaces} (replaced)";
}
