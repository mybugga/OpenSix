using System.Buffers.Binary;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gltf;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A drawable of a GTA V ped folder: its kind (uppr), texture variants (a, b...) and material layers.</summary>
public sealed record Gta6SourceDrawable(string Drawable, string Kind, IReadOnlyList<string> Variants, int Layers, int InnermostLayer = -1);

/// <summary>A donor candidate: its outfits and the parts its default outfit wears.</summary>
public sealed record Gta6DonorInfo(string Model, int Outfits, IReadOnlyList<string> Parts);

/// <summary>
/// Ports a model into GTA VI as an addon ped, the steps the porter runs one after another, each its own call:
/// <list type="number">
/// <item><see cref="ImportAsync"/>: the source into Blender (a GTA V ped folder through Sollumz, or a model file of any of
/// <see cref="Gta6PortSource.ModelExtensions"/>, given GTA V's skeleton by <see cref="Gta6ModelRigging"/>), saved as
/// <c>source.blend/.glb</c> in the work folder;</item>
/// <item><see cref="FitAsync"/>: its limbs turned to a GTA VI ped's rest pose, <c>fitted.blend/.glb</c>;</item>
/// <item><see cref="BuildPack"/>: every chosen part built into the donor's part entries, with its textures and the kit
/// plan, into a pack file (<see cref="Gta6ModelPack"/>);</item>
/// <item><see cref="Gta6AddonInstaller.Install"/>: the pack into the game's mods folder.</item>
/// </list>
/// <see cref="PortAsync"/> runs them all. The options are <see cref="Gta6PortOptions"/>.
/// </summary>
public static class Gta6ModelPort
{
    static readonly Regex DrawableName = new(@"^([a-z]+)_(\d{3})_([a-z])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsGtavPedFolder(string source) => Directory.Exists(source) && Directory.EnumerateFiles(source, "*.ydd").Any();

    // ------------------------------------------------------------------ choosing

    /// <summary>
    /// The drawables of a GTA V ped folder: its component .ydd files, or the components of a single-file ped's
    /// <paramref name="dictionary"/> (named by their hashes), with their texture variants (from the .ytd file names, or the
    /// texture names inside the .ytd files), layer counts and the innermost layer (the scalp of layered hair).
    /// </summary>
    public static IReadOnlyList<Gta6SourceDrawable> ScanSource(string folder, string? dictionary = null)
    {
        var textureNames = Directory.EnumerateFiles(folder, "*.ytd").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToList();
        if (dictionary != null)
            foreach (string ytd in Directory.EnumerateFiles(folder, "*.ytd"))
                textureNames.AddRange(Gta6AddonParts.TextureFinder.Load(ytd).Select(t => Path.GetFileNameWithoutExtension(t.Name)));
        var result = new List<Gta6SourceDrawable>();
        foreach (var (name, drawable) in LoadSource(folder, dictionary).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            var match = DrawableName.Match(name);
            string prefix = $"{match.Groups[1].Value}_diff_{match.Groups[2].Value}_".ToLowerInvariant();
            var variants = textureNames.Where(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && t.Length > prefix.Length)
                .Select(t => t[prefix.Length..(prefix.Length + 1)].ToLowerInvariant()).Distinct().Order().ToList();
            var layers = drawable.Lods[0];
            // The innermost layer: the one with the smallest box (a hair's scalp shell; the outer shells stand off it). Only
            // for layers that are shells round one another: Ezio's "hair" holds his hood, shirt and sleeves as its layers,
            // and keeping the smallest left him without them.
            int innermost = layers.Count > 1
                ? layers.Select((geometry, i) => (Volume: Volume(geometry), i)).MinBy(l => l.Volume).i
                : -1;
            if (innermost >= 0 && !AreShells(layers, innermost))
                innermost = -1;
            result.Add(new Gta6SourceDrawable(name, match.Groups[1].Value.ToLowerInvariant(), variants.Count > 0 ? variants : ["a"], Math.Max(1, layers.Count), innermost));
        }
        return result;
    }

    // The component drawables of a GTA V ped folder, by name: its component .ydd files, or a single-file ped's dictionary.
    internal static List<(string Name, Drawable Drawable)> LoadSource(string folder, string? dictionary)
    {
        var drawables = new List<(string Name, Drawable Drawable)>();
        if (dictionary != null)
        {
            string path = Path.Combine(folder, dictionary);
            foreach (var drawable in Drawable.LoadAll(File.ReadAllBytes(path), Path.GetFileName(path)))
                if (Gta6PortSource.ComponentName(drawable.DictionaryHash) is { } name)
                    drawables.Add((name, drawable));
        }
        else
            foreach (string file in Directory.EnumerateFiles(folder, "*.ydd").Order(StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!DrawableName.IsMatch(name))
                    continue;
                try
                {
                    drawables.Add((name, Drawable.LoadAll(File.ReadAllBytes(file), Path.GetFileName(file))[0]));
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
                {
                }
            }
        return drawables;
    }

    // Whether a drawable's layers are shells round its innermost one (hair over a scalp): each layer head-sized (no side
    // over 45 cm) and about the same place (its centre within 15 cm). Thor's three are at most 22 cm across; Ezio's shirt
    // layer is a metre wide.
    internal static bool AreShells(IReadOnlyList<DrawableGeometry> layers, int innermost)
    {
        static (System.Numerics.Vector3 Low, System.Numerics.Vector3 High) Box(DrawableGeometry geometry)
        {
            var points = geometry.Positions();
            return points.Length == 0 ? default : (points.Aggregate(System.Numerics.Vector3.Min), points.Aggregate(System.Numerics.Vector3.Max));
        }
        var inner = Box(layers[innermost]);
        var innerCentre = (inner.Low + inner.High) / 2;
        foreach (var layer in layers)
        {
            var (low, high) = Box(layer);
            var size = high - low;
            if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) > 0.45f || System.Numerics.Vector3.Distance((low + high) / 2, innerCentre) > 0.15f)
                return false;
        }
        return true;
    }

    static float Volume(DrawableGeometry geometry)
    {
        var points = geometry.Positions();
        if (points.Length == 0)
            return float.MaxValue;
        var low = points.Aggregate(System.Numerics.Vector3.Min);
        var high = points.Aggregate(System.Numerics.Vector3.Max);
        var size = high - low;
        return size.X * size.Y * size.Z;
    }

    /// <summary>A donor candidate's outfits and default parts.</summary>
    public static Gta6DonorInfo DonorInfo(string gameFolder, Rpf9Keys keys, string model, bool female = false)
    {
        var outfits = Gta6PedAssembly.Outfits(gameFolder, keys, model);
        var ped = Gta6PedAssembly.LoadDressed(gameFolder, keys, model, female ? "ambient_femalebody" : "ambient_malebody");
        return new Gta6DonorInfo(model, outfits.Count, ped.Parts);
    }

    // Which donor part a GTA V drawable kind goes to, by the words of the part's name, the first word found winning
    // (GTA VI's modular parts: head_mr1_base_000_m_full, tanktopcasual_mr1_009..., and the demon's own words).
    static readonly (string Kind, string[] Words)[] Categories =
    [
        ("head", ["_head_"]),
        ("uppr", ["bodyupper", "upper", "uppr", "tshirt", "shirt", "jacket", "hoodie", "tanktop", "vest", "coat", "sweater", "top"]),
        ("lowr", ["bodylower", "lower", "lowr", "pants", "jeans", "shorts", "trouser", "skirt"]),
        ("feet", ["loweraccs", "shoe", "boot", "sneaker", "sandal", "_feet_"]),
        ("hand", ["upperaccs", "glove", "_hand_"]),
        ("hair", ["_hair", "helmet", "hat", "cap"]),
        ("teef", ["horns", "teeth", "teef"]),
        ("berd", ["_beard", "stache"]),
        ("accs", ["accs", "necklace", "chain", "watch", "belt"]),
    ];

    // Where a drawable goes when the template has no part left for it: built together with the drawable of the first of
    // these kinds that has a part (a vest over the torso, a beard with the head).
    static readonly Dictionary<string, string[]> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["accs"] = ["uppr", "head", "lowr"], ["task"] = ["uppr", "lowr"], ["jbib"] = ["uppr", "lowr"], ["decl"] = ["uppr", "lowr"],
        ["hand"] = ["uppr", "lowr"], ["feet"] = ["lowr", "uppr"], ["lowr"] = ["uppr", "feet"], ["uppr"] = ["lowr", "head"],
        ["berd"] = ["head", "hair"], ["teef"] = ["head"], ["hair"] = ["head"], ["head"] = ["uppr", "hair"],
    };

    /// <summary>
    /// The donor part each chosen source drawable takes over, by the parts' names. Every chosen drawable gets one: when the
    /// template runs out of parts (eight on ex_dtchdt_m_00), a drawable is built together with a related one into its part
    /// (<see cref="Hosts"/>). Donor parts left over (eyes, brows, a watch...) are hidden, so nothing of the donor shows.
    /// </summary>
    public static void AutoMap(Gta6PortOptions options, IReadOnlyList<string> donorParts)
    {
        var free = donorParts.ToList();
        foreach (var part in options.Parts)
            part.Targets.Clear();
        foreach (var (kind, words) in Categories)
        {
            var part = options.Parts.FirstOrDefault(p => p.Enabled && p.Drawable.StartsWith(kind + "_", StringComparison.OrdinalIgnoreCase));
            if (part == null)
                continue;
            var target = words.Select(w => free.FirstOrDefault(t => ("_" + t).Contains(w, StringComparison.OrdinalIgnoreCase) && !t.Contains("_eyes", StringComparison.Ordinal)))
                .FirstOrDefault(t => t != null);
            if (target == null)
                continue;
            part.Targets.Add(target);
            free.Remove(target);
        }
        // Chosen drawables of no kind the template has (a beard on a template without one) take a part left over (not the
        // eyes); with none left, they share a related drawable's part.
        foreach (var part in options.Parts.Where(p => p.Enabled && p.Targets.Count == 0))
        {
            if (free.FirstOrDefault(t => !t.Contains("_eyes", StringComparison.Ordinal)) is { } spare)
            {
                part.Targets.Add(spare);
                free.Remove(spare);
                continue;
            }
            string kind = part.Drawable.Split('_')[0];
            var host = (Hosts.TryGetValue(kind, out var kinds) ? kinds : [])
                .Select(k => options.Parts.FirstOrDefault(p => p != part && p.Enabled && p.Targets.Count > 0 && p.Drawable.StartsWith(k + "_", StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(p => p != null)
                ?? options.Parts.FirstOrDefault(p => p != part && p.Enabled && p.Targets.Count > 0);
            if (host != null)
                part.Targets.Add(host.Targets[0]);
        }
        // What is left hides the template's other parts, each built empty. (They used to be added to the teeth or head part:
        // every one got a whole copy of that mesh, a dozen copies drawn in one place, and the model came out dark and
        // blotchy where they fought, 2026-12-13.)
        options.Hide = free;
    }

    // ------------------------------------------------------------------ Blender steps

    const string HiddenPart = "<hidden>";
    static readonly uint EmissiveShader = Hashing.GtaHash.Joaat("ped_emissive");

    // A chosen drawable ready to build: its mesh, each of its geometries' colour map, and its own normal map.
    sealed record PreparedPart(GltfSkinnedMesh Mesh, IReadOnlyList<Texture?> Colours, string? NormalFile, string? NormalName);

    // A mesh of the first triangle of a mesh's first geometry: next to nothing, for a template part that must show nothing.
    static GltfSkinnedMesh EmptyMesh(GltfSkinnedMesh source)
    {
        var geometry = source.Drawable.Lods[0].First(g => g.Indices.Length >= 3);
        // Only the triangle's three vertices (the whole vertex buffer made every hidden part take minutes to convert).
        var vertices = new byte[geometry.Stride * 3];
        for (int k = 0; k < 3; k++)
            geometry.Vertices.AsSpan(geometry.Indices[k] * geometry.Stride, geometry.Stride).CopyTo(vertices.AsSpan(k * geometry.Stride));
        var one = new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex, VertexCount = 3, Stride = geometry.Stride,
            ComponentFlags = geometry.ComponentFlags, ComponentTypes = geometry.ComponentTypes, Vertices = vertices,
            Indices = [0, 1, 2],
            RigidBoneIndex = geometry.RigidBoneIndex, BonePalette = geometry.BonePalette,
        };
        var drawable = new Drawable { Name = source.Drawable.Name, Skeleton = source.Drawable.Skeleton, BoundsMin = source.Drawable.BoundsMin, BoundsMax = source.Drawable.BoundsMax };
        drawable.Shaders.AddRange(source.Drawable.Shaders);
        drawable.Lods[0].Add(one);
        return source with { Drawable = drawable, Materials = source.Materials.Take(1).ToList() };
    }

    public static string SourceStem(string work) => Path.Combine(work, "source");
    public static string FittedStem(string work) => Path.Combine(work, "fitted");

    /// <summary>The source into Blender: <c>source.blend</c> and <c>source.glb</c> in the work folder.</summary>
    public static async Task ImportAsync(Gta6PortOptions options, string work, string blender, Action<string> log, CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(work);
        int exit;
        if (IsGtavPedFolder(options.Source))
        {
            var parts = options.Parts.Where(p => p.Enabled && p.Targets.Count > 0).ToList();
            if (parts.Count == 0)
                throw new InvalidOperationException("No part is chosen.");
            string variants = string.Join(",", parts.Select(p => $"{p.Drawable}={p.Variant}"));
            exit = await BlenderRunner.RunAsync(blender, "import_gtav_ped.py", [options.Source, SourceStem(work), string.Join(",", parts.Select(p => p.Drawable)), variants,
                options.SourceDictionary ?? ""], null, log, cancellation).ConfigureAwait(false);
        }
        else if (File.Exists(options.Source))
        {
            await ImportModelAsync(options, work, blender, log, cancellation).ConfigureAwait(false);
            return;
        }
        else
            throw new FileNotFoundException($"The source {options.Source} was not found.");
        if (exit != 0 || !File.Exists(SourceStem(work) + ".blend"))
            throw new InvalidOperationException($"Blender could not import the model (exit code {exit}). The porter's log shows Blender's own message.");
    }

    // A model file: Blender imports it and lists its skeleton and meshes, the skeleton is planned here (its bones renamed to
    // GTA V's, or a new one made), and Blender applies that. Collada and 3DS, which Blender no longer imports, are read into
    // a .blend first.
    static async Task ImportModelAsync(Gta6PortOptions options, string work, string blender, Action<string> log, CancellationToken cancellation)
    {
        string stem = SourceStem(work), source = options.Source;
        foreach (string stale in new[] { stem + ".blend", stem + ".glb", Gta6ModelRigging.ScenePath(stem), Gta6ModelRigging.PlanPath(stem) })
            if (File.Exists(stale))
                File.Delete(stale);
        if (Gta6PortSource.LegacyExtensions.Contains(Path.GetExtension(source).ToLowerInvariant()))
        {
            string legacy = stem + "_legacy.blend";
            int read = await BlenderRunner.RunAsync(blender, "import_legacy.py", [source, legacy], null, log, cancellation).ConfigureAwait(false);
            if (read != 0 || !File.Exists(legacy))
                throw new InvalidOperationException($"{Path.GetFileName(source)} could not be read (exit code {read}). The porter's log shows why.");
            source = legacy;
        }
        int exit = await BlenderRunner.RunAsync(blender, "import_any.py", [source, stem, Path.GetDirectoryName(Path.GetFullPath(options.Source))!],
            null, log, cancellation).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(Gta6ModelRigging.ScenePath(stem)))
            throw new InvalidOperationException($"Blender could not import the model (exit code {exit}). The porter's log shows Blender's own message.");
        foreach (string line in await Task.Run(() => Gta6ModelRigging.Plan(stem, options.Rig), cancellation).ConfigureAwait(false))
            log("RIG " + line);
        exit = await BlenderRunner.RunAsync(blender, "apply_rig.py", [stem], stem + ".blend", log, cancellation).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(stem + ".glb"))
            throw new InvalidOperationException($"Blender could not give the model its skeleton (exit code {exit}). The porter's log shows Blender's own message.");
    }

    /// <summary>
    /// The source imported and fitted with every one of its parts (whether chosen or not), in <paramref name="work"/>, so that
    /// a preview or port of any choice of them needs no Blender run. Skipped when the same source was fitted the same way
    /// already; true when Blender ran.
    /// </summary>
    public static async Task<bool> FitAllAsync(Gta6PortOptions options, string gameFolder, Rpf9Keys keys, string work, string blender,
        Action<string> log, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        string stamp = Path.Combine(work, "fitted.key"), key = FitKey(options);
        if (File.Exists(stamp) && File.ReadAllText(stamp) == key && File.Exists(FittedStem(work) + ".glb"))
            return false;
        if (File.Exists(stamp))
            File.Delete(stamp);
        var all = new Gta6PortOptions
        {
            Name = options.Name, Source = options.Source, SourceDictionary = options.SourceDictionary, Body = options.Body,
            FitTo = options.FitTo, Fit = options.Fit, Rig = options.Rig,
            Parts = [.. FittedParts(options).Select(p => new Gta6PortPart { Drawable = p.Drawable, Variant = p.Variant, Enabled = true, Targets = ["-"] })],
        };
        progress?.Report(new("Importing the source in Blender", 0.1));
        await ImportAsync(all, work, blender, log, cancellation).ConfigureAwait(false);
        progress?.Report(new("Fitting it to GTA VI's skeleton", 0.5));
        await FitAsync(all, gameFolder, keys, work, blender, log, cancellation).ConfigureAwait(false);
        File.WriteAllText(stamp, key);
        return true;
    }

    /// <summary>What the Blender stage depends on: a fit made with the same key holds every part as this one would.</summary>
    public static string FitKey(Gta6PortOptions options) => string.Join("|",
        options.Source, options.SourceDictionary ?? "", options.Body, options.FitTo, options.Fit.PoseLimbs ? "pose" : "nopose", RigKey(options.Rig),
        string.Join(",", FittedParts(options).Select(p => $"{p.Drawable}={p.Variant}").Order(StringComparer.Ordinal)));

    static string RigKey(Gta6PortRigOptions rig) => $"{rig.Mode}{(rig.Stiff ? " stiff" : "")}" +
        string.Concat((rig.Markers ?? []).OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $" {m.Key}={string.Join(",", m.Value)}"));

    // The parts a fit brings: all of a ped's (so ticking another needs no new fit), but only the chosen ones of a ped with
    // a wardrobe of drawables (an add-on pack's hundreds of components): importing those all at once is slow and Blender
    // loses their names.
    const int MaxFittedParts = 24;

    static IEnumerable<Gta6PortPart> FittedParts(Gta6PortOptions options) =>
        options.Parts.Count <= MaxFittedParts ? options.Parts : options.Parts.Where(p => p.Enabled);

    /// <summary>The GTA VI ped the model is fitted to, as glTF (made once, kept in the data folder).</summary>
    public static string ReferencePed(string gameFolder, Rpf9Keys keys, Gta6PortOptions options)
    {
        string path = Path.Combine(AppDataFolder.Path, "port", "gta6", $"{options.FitTo}_{options.Body}.glb");
        if (File.Exists(path))
            return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool female = options.Body == "female";
        var names = Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile);
        var ped = options.FitTo is Gta6PedAssembly.JasonModel or Gta6PedAssembly.LuciaModel
            ? Gta6PedAssembly.LoadDefault(gameFolder, keys, female, names)
            : Gta6PedAssembly.LoadDressed(gameFolder, keys, options.FitTo, female ? "ambient_femalebody" : "ambient_malebody", names: names);
        GltfSkinnedWriter.Write(path, ped.ViewSkeleton, ped.Drawables, ped.Parts);
        return path;
    }

    /// <summary>The model posed like GTA VI's skeleton (or not, <see cref="Gta6PortFitOptions.PoseLimbs"/>): <c>fitted.blend/.glb</c>.</summary>
    public static async Task FitAsync(Gta6PortOptions options, string gameFolder, Rpf9Keys keys, string work, string blender, Action<string> log,
        CancellationToken cancellation = default)
    {
        string reference = await Task.Run(() => ReferencePed(gameFolder, keys, options), cancellation).ConfigureAwait(false);
        var args = new List<string> { reference, FittedStem(work) };
        if (!options.Fit.PoseLimbs)
            args.Add("nopose");
        int exit = await BlenderRunner.RunAsync(blender, "fit_to_gta6.py", args, SourceStem(work) + ".blend", log, cancellation).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(FittedStem(work) + ".glb"))
            throw new InvalidOperationException($"The fit in Blender failed (exit {exit}); see the log.");
    }

    /// <summary>Every drawable of a GTA V ped folder (the chosen variants) side by side, as a picture.</summary>
    public static async Task<string> RenderLineupAsync(string source, IReadOnlyList<Gta6PortPart> parts, string work, string blender, Action<string> log,
        CancellationToken cancellation = default, string? dictionary = null)
    {
        string stem = Path.Combine(work, "lineup"), picture = stem + ".png";
        int exit = await BlenderRunner.RunAsync(blender, "import_gtav_ped.py", [source, stem, string.Join(",", parts.Select(p => p.Drawable)),
            string.Join(",", parts.Select(p => $"{p.Drawable}={p.Variant}")), dictionary ?? ""], null, log, cancellation).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(stem + ".blend"))
            throw new InvalidOperationException($"Blender could not import the parts (exit {exit}); see the log.");
        await BlenderRunner.RunAsync(blender, "render_lineup.py", [picture], stem + ".blend", log, cancellation).ConfigureAwait(false);
        return File.Exists(picture) ? picture : throw new InvalidOperationException("Blender made no lineup picture; see the log.");
    }

    /// <summary>A drawable's material layers one by one, on the head, as a picture (from the imported source).</summary>
    public static async Task<string> RenderLayersAsync(string work, string drawable, string blender, Action<string> log, CancellationToken cancellation = default)
    {
        string picture = Path.Combine(work, $"layers_{drawable}.png");
        await BlenderRunner.RunAsync(blender, "render_layers.py", [drawable, picture], SourceStem(work) + ".blend", log, cancellation).ConfigureAwait(false);
        return File.Exists(picture) ? picture : throw new InvalidOperationException("Blender made no layers picture; see the log.");
    }

    /// <summary>The fitted model, front view, as a picture.</summary>
    public static async Task<string> RenderPreviewAsync(string work, string blender, Action<string> log, CancellationToken cancellation = default)
    {
        string picture = Path.Combine(work, "preview.png");
        await BlenderRunner.RunAsync(blender, "render_preview.py", [picture], FittedStem(work) + ".blend", log, cancellation).ConfigureAwait(false);
        return File.Exists(picture) ? picture : throw new InvalidOperationException("Blender made no preview; see the log.");
    }

    // ------------------------------------------------------------------ building

    /// <summary>
    /// Builds the fitted model (<c>fitted.glb</c> in <paramref name="work"/>) into a pack: each chosen part into every entry of
    /// its donor parts on the legacy ped template (any size), its colour map (and normal map, per the options) as pack
    /// textures, and what the donor's kit should name.
    /// </summary>
    public static IReadOnlyList<string> BuildPack(Gta6PortOptions options, string gameFolder, Rpf9Keys keys, string work, string packPath,
        IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var (manifest, files, log) = Build(options, gameFolder, keys, work, preview: false, progress, cancellation);
        Gta6ModelPack.Write(packPath, manifest, files);
        progress?.Report(new("Pack written", 1));
        log.Add($"{manifest.Parts.Count} part entries and {manifest.Textures.Count} textures packed into {packPath}.");
        return log;
    }

    /// <summary>
    /// The model's parts as the game will get them, for a preview: each chosen part built into its template parts' main
    /// entry (no +hi/+lo levels, no pack textures; the colour map is embedded in the part as in the pack), in memory.
    /// </summary>
    public static IReadOnlyList<Gta6DrawableFile> BuildPreview(Gta6PortOptions options, string gameFolder, Rpf9Keys keys, string work,
        CancellationToken cancellation = default)
    {
        var (manifest, files, _) = Build(options, gameFolder, keys, work, preview: true, null, cancellation);
        return [.. manifest.Parts.Select(part => Gta6DrawableFile.Load(files[part.File], part.Flags, part.Kind))];
    }

    static (Gta6PackManifest Manifest, Dictionary<string, byte[]> Files, List<string> Log) Build(Gta6PortOptions options, string gameFolder,
        Rpf9Keys keys, string work, bool preview, IProgress<Gta6ImportProgress>? progress, CancellationToken cancellation)
    {
        if (options.Name.Length == 0)
            throw new InvalidOperationException("The model has no name.");
        var log = new List<string>();
        string gltf = FittedStem(work) + ".glb";
        var meshes = GltfSkinnedReader.Read(gltf);
        // The rig the parts go onto: the skeleton most parts use (the ped's, posed by the fit), the larger on a tie. Not
        // simply the largest: a part's own skeleton left unposed made Mai S's arms and fingers come out wrong (2026-12-14).
        var rig = meshes.GroupBy(m => m.Skeleton).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Bones.Count).FirstOrDefault()?.Key;
        if (rig != null)
            meshes = [.. meshes.Select(m => m.Skeleton == rig ? m : Gta6AddonParts.OnRig(m, rig, log))];
        bool female = options.Body == "female";
        var body = Gta6PedAssembly.LoadBodySkeleton(gameFolder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
        bool gtav = IsGtavPedFolder(options.Source);
        var finder = new Gta6AddonParts.TextureFinder(gtav ? options.Source : null);
        string legacy = Gta6PedAssembly.LegacyPedPart(female);
        // A pack is shared: it names its source by file or folder name only, never by a path on this PC.
        var shared = System.Text.Json.JsonSerializer.Deserialize<Gta6PortOptions>(System.Text.Json.JsonSerializer.Serialize(options, Gta6PortOptions.Json), Gta6PortOptions.Json)!;
        shared.Source = Path.GetFileName(options.Source.TrimEnd('\\', '/'));
        var manifest = new Gta6PackManifest { Name = options.Name, Donor = options.Donor, Options = shared };
        var files = new Dictionary<string, byte[]>();
        // The legacy template's levels, each read once (each read opens packs.rpf: per entry, a port of many parts took minutes).
        var templates = new Dictionary<string, (byte[] Data, ulong Flags, uint Kind)>();
        (byte[] Data, ulong Flags, uint Kind) Template(string variant)
        {
            if (!templates.TryGetValue(variant, out var found))
                templates[variant] = found = Gta6PedAssembly.ExtractPart(gameFolder, keys, legacy + variant)
                    ?? Gta6PedAssembly.ExtractPart(gameFolder, keys, legacy) ?? throw new InvalidDataException($"The legacy ped template {legacy} was not found.");
            return found;
        }
        GltfSkinnedMesh? MeshOf(Gta6PortPart part) =>
            meshes.FirstOrDefault(m => string.Equals(m.Name, part.Drawable + "_mesh", StringComparison.OrdinalIgnoreCase))
                ?? meshes.FirstOrDefault(m => string.Equals(m.Name, part.Drawable, StringComparison.OrdinalIgnoreCase));
        var chosen = options.Parts.Where(p => p.Enabled && p.Targets.Count > 0).ToList();
        // A chosen drawable the import brought no mesh for (Blender's importer leaves some out, such as the GTA V cops'
        // task_000_u) is skipped; its parts are hidden unless another drawable goes there.
        var skipped = chosen.Where(p => MeshOf(p) == null).ToList();
        if (skipped.Count == chosen.Count && chosen.Count > 0)
            throw new InvalidDataException($"The fitted model has no mesh for {string.Join(", ", skipped.Select(p => p.Drawable))} (it has {string.Join(", ", meshes.Select(m => m.Name))}).");
        foreach (var part in skipped)
        {
            log.Add($"{part.Drawable}: the import brought no mesh for it (Blender left it out); skipped.");
            chosen.Remove(part);
        }
        // Each donor part and the chosen drawables built into it, in order (several when the template ran out of parts).
        var groups = chosen.SelectMany(p => p.Targets.Select(t => (Target: t, Part: p))).GroupBy(x => x.Target, StringComparer.Ordinal)
            .Select(g => (Target: g.Key, Parts: g.Select(x => x.Part).Distinct().ToList())).ToList();
        // The template parts to hide, each built from a mesh of one tiny triangle (no colour map).
        var hiddenTargets = options.Hide.Concat(skipped.SelectMany(p => p.Targets)).Where(t => groups.All(g => g.Target != t)).Distinct().ToList();
        if (hiddenTargets.Count > 0 && chosen.Count > 0)
            groups.AddRange(hiddenTargets.Select(t => (t, new List<Gta6PortPart> { new() { Drawable = HiddenPart, Enabled = true, Targets = [t] } })));
        int total = groups.Count, done = 0;
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));

        void AddTexture(string name, byte[] bgra, int width, int height, bool normal, string archive)
        {
            if (preview || manifest.Textures.Any(t => t.Name == name))
                return;
            (bgra, width, height) = Fit(bgra, width, height, options.Textures.MaxSize);
            string file = $"textures/{name}.bgra";
            files[file] = bgra;
            manifest.Textures.Add(new Gta6PackTexture(name, file, width, height, normal, normal ? 0xFFFF8080u : Average(bgra), archive));
        }

        // The GTA V shaders of each source drawable: which of its materials are see-through.
        Dictionary<string, IReadOnlyList<DrawableShader>>? sourceShaders = null;
        if (gtav)
            try
            {
                sourceShaders = LoadSource(options.Source, options.SourceDictionary).GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => (IReadOnlyList<DrawableShader>)g.First().Drawable.Shaders, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or IOException)
            {
                log.Add($"The source's shaders could not be read ({error.Message}): every material with see-through pixels is cut.");
            }
        var decoded = new Dictionary<Texture, byte[]>(ReferenceEqualityComparer.Instance);
        byte[] Pixels(Texture texture) => decoded.TryGetValue(texture, out var found) ? found : decoded[texture] = Imaging.BcDecoder.DecodeToBgra(texture, 0);

        // Each chosen drawable as it is built: its mesh (the layers kept, see-through triangles cut) and each geometry's
        // colour map. Made once, whatever parts it goes into.
        var prepared = new Dictionary<Gta6PortPart, PreparedPart>();
        PreparedPart Prepare(Gta6PortPart part)
        {
            if (prepared.TryGetValue(part, out var known))
                return known;
            var mesh = MeshOf(part)!;
            // Layers are counted in the GTA V drawable; the import joins geometries that share a material, so a layer the
            // fitted mesh doesn't have is no choice at all: then every layer is kept.
            if (part.Layers is { Length: > 0 } wanted && !wanted.Any(i => i < mesh.Drawable.Lods[0].Count))
                log.Add($"{part.Drawable}: layers {string.Join(", ", wanted)} aren't in the imported mesh ({mesh.Drawable.Lods[0].Count} layer(s)); all are kept.");
            else if (part.Layers is { Length: > 0 } keep)
            {
                var only = new Drawable { Name = mesh.Drawable.Name, Skeleton = mesh.Drawable.Skeleton, BoundsMin = mesh.Drawable.BoundsMin, BoundsMax = mesh.Drawable.BoundsMax };
                only.Shaders.AddRange(mesh.Drawable.Shaders);
                only.Lods[0].AddRange(mesh.Drawable.Lods[0].Where((_, i) => keep.Contains(i)));
                mesh = mesh with { Drawable = only, Materials = [.. mesh.Materials.Where((_, i) => keep.Contains(i))] };
                log.Add($"{part.Drawable}: layers {string.Join(", ", keep)} kept.");
            }
            // Its colour map: a GTA V drawable's own set (as the game picks it), else the material's, else the raw pixels
            // import_any.py wrote for a model file. A material named after another map (a drawable of several) shows that.
            Texture? main = null;
            if (gtav)
                main = finder.FindSet(part.Drawable, part.Variant).Texture
                    ?? finder.Find(Gta6AddonParts.BaseName(mesh.Materials.FirstOrDefault(m => m.Length > 0) ?? "")).Texture;
            else if (ReadRaw(Path.Combine(work, "source_textures", part.Drawable + ".bgra")) is var (rawPixels, rawWidth, rawHeight))
            {
                // At the size the pack keeps: the part embeds it too, and an 8192x8192 one (a generated model's) overran the part.
                (rawPixels, rawWidth, rawHeight) = Fit(rawPixels, rawWidth, rawHeight, options.Textures.MaxSize);
                main = new Texture { Name = part.Drawable, Width = rawWidth, Height = rawHeight, Levels = 1, Stride = rawWidth * 4, Format = TextureFormat.A8R8G8B8, Data = rawPixels };
            }
            var shaders = sourceShaders?.GetValueOrDefault(part.Drawable);
            if (shaders?.Any(s => s.NameHash == EmissiveShader) == true)
                log.Add($"{part.Drawable}: glows in GTA V (ped_emissive); GTA VI's template has no glow, so it is drawn plain.");
            Texture? ColourOf(string material) => (gtav ? Gta6PortColours.ColourOf(finder, part, shaders, material) : null) ?? main;
            var geometries = mesh.Drawable.Lods[0];
            var kept = new List<DrawableGeometry>();
            var colours = new List<Texture?>();
            var materials = new List<string>();
            int dropped = 0, triangles = 0;
            bool solid = false;
            for (int i = 0; i < geometries.Count; i++)
            {
                string material = i < mesh.Materials.Count ? mesh.Materials[i] : "";
                var colour = ColourOf(material);
                var geometry = geometries[i];
                // Cut-out triangles (hair cards, fringes) are see-through where their colour map's alpha is: the template
                // draws opaque, so they are left out. Only where the GTA V shader draws see-through at all.
                if (colour != null && options.Mesh.CutOut && Gta6AddonParts.AnyClear(Pixels(colour)))
                {
                    if (!Gta6PortColours.MaySeeThrough(shaders, material, mesh.Materials))
                        solid = true;
                    else
                    {
                        var (cut, cutCount, count) = Gta6AddonParts.CutOut(geometry, Pixels(colour), colour.Width, colour.Height, options.Mesh.CutOutThreshold);
                        (dropped, triangles) = (dropped + cutCount, triangles + count);
                        if (cut == null)
                            continue;
                        geometry = cut;
                    }
                }
                kept.Add(geometry);
                colours.Add(colour);
                materials.Add(material);
            }
            if (kept.Count == 0)
            {
                // All of it see-through: kept whole rather than lost.
                log.Add($"{part.Drawable}: every triangle is see-through in its colour map; it is kept whole.");
                kept = [.. geometries];
                materials = [.. geometries.Select((_, i) => i < mesh.Materials.Count ? mesh.Materials[i] : "")];
                colours = [.. materials.Select(ColourOf)];
            }
            else if (dropped > 0)
                log.Add($"{part.Drawable}: {dropped:N0} of {triangles:N0} triangles see-through, left out.");
            if (solid)
                log.Add($"{part.Drawable}: see-through pixels in its colour map, but GTA V draws it solid: nothing left out there.");
            var built = new Drawable { Name = mesh.Drawable.Name, Skeleton = mesh.Drawable.Skeleton, BoundsMin = mesh.Drawable.BoundsMin, BoundsMax = mesh.Drawable.BoundsMax };
            built.Shaders.AddRange(mesh.Drawable.Shaders);
            built.Lods[0].AddRange(kept);
            var (normalFile, normalName) = gtav ? Gta6AddonParts.NormalMapOf(Path.Combine(options.Source, part.Drawable + ".ydd")) : (null, null);
            return prepared[part] = new PreparedPart(mesh with { Drawable = built, Materials = materials }, colours, normalFile, normalName);
        }

        foreach (var (target, parts) in groups)
        {
            cancellation.ThrowIfCancellationRequested();
            if (parts is [{ Drawable: HiddenPart }])
            {
                var first = chosen[0];
                var source = meshes.FirstOrDefault(m => string.Equals(m.Name, first.Drawable + "_mesh", StringComparison.OrdinalIgnoreCase))
                    ?? meshes.FirstOrDefault(m => string.Equals(m.Name, first.Drawable, StringComparison.OrdinalIgnoreCase)) ?? meshes[0];
                var empty = EmptyMesh(source);
                progress?.Report(new($"Hiding {target}", 0.05 + 0.9 * done++ / Math.Max(1, total)));
                var (hiddenArchiveName, hiddenArchive, hiddenEntries) = Gta6AddonParts.FindPart(packs, target);
                using (hiddenArchive)
                    foreach (var entry in hiddenEntries)
                    {
                        string entryName = Gta6AddonParts.EntryName(hiddenArchive, entry, target);
                        if (preview && (entryName.EndsWith("+hi", StringComparison.Ordinal) || entryName.EndsWith("+lo", StringComparison.Ordinal)))
                            continue;
                        string variant = entryName.EndsWith("+hi", StringComparison.Ordinal) ? "+hi" : entryName.EndsWith("+lo", StringComparison.Ordinal) ? "+lo" : "";
                        var replaced = Gta6DrawableFile.Load(hiddenArchive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables[0];
                        var (templateData, templateFlags, templateKind) = Template(variant);
                        var conversion = Gta6PedPartConverter.Convert(templateData, templateFlags, templateKind, empty.Drawable, empty.Skeleton, body,
                            new Gta6PedPartOptions { Retarget = options.Fit.Retarget, Replaced = replaced, Name = replaced.Name });
                        string file = $"parts/{entryName}.zdd";
                        files[file] = conversion.Data;
                        manifest.Parts.Add(new Gta6PackPart(hiddenArchiveName, entryName, file, conversion.ResourceFlags, conversion.Kind, conversion.Vertices, conversion.Triangles));
                    }
                log.Add($"{target}: hidden (the model has nothing for it).");
                continue;
            }

            // What goes into this part: one drawable, or several built together (all on the one rig).
            var pieces = parts.Select(p => (Part: p, Built: Prepare(p))).ToList();
            var skeleton = pieces[0].Built.Mesh.Skeleton;
            foreach (var other in pieces.Where(p => p.Built.Mesh.Skeleton != skeleton).ToList())
            {
                log.Add($"{other.Part.Drawable}: its bones aren't on the rest of the model's rig; left out of {target}.");
                pieces.Remove(other);
            }
            string label = string.Join(" + ", pieces.Select(p => p.Part.Drawable));
            if (pieces.Count > 1)
                log.Add($"{label}: built together into {target} (the template has no part of its own left for each).");
            var geometries = pieces.SelectMany(p => p.Built.Mesh.Drawable.Lods[0]).ToList();
            var colours = pieces.SelectMany(p => p.Built.Colours).ToList();
            // One colour map per part in the game: several (drawables built together, or one of several materials) go side
            // by side into one, each geometry's UVs moved into its map's place.
            var maps = colours.OfType<Texture>().DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Texture? diffuse = maps.FirstOrDefault();
            byte[]? diffusePixels = diffuse == null ? null : Pixels(diffuse);
            if (maps.Count > 1)
            {
                var atlas = Gta6PortColours.Build(maps, options.Textures.MaxSize, $"{target}_atlas");
                int CellOf(Texture? colour) => colour == null ? 0 : maps.FindIndex(m => string.Equals(m.Name, colour.Name, StringComparison.OrdinalIgnoreCase));
                geometries = [.. geometries.Select((g, i) => Gta6PortColours.IntoCell(g, atlas.Cells[CellOf(colours[i])].Offset, atlas.Cells[CellOf(colours[i])].Scale))];
                (diffuse, diffusePixels) = (atlas.Texture, atlas.Pixels);
                log.Add($"{target}: {maps.Count} colour maps ({string.Join(", ", maps.Select(m => m.Name))}) side by side in one of {atlas.Width}x{atlas.Height}.");
            }
            var first0 = pieces[0].Built.Mesh;
            var combined = new Drawable
            {
                Name = first0.Drawable.Name, Skeleton = first0.Drawable.Skeleton,
                BoundsMin = pieces.Select(p => p.Built.Mesh.Drawable.BoundsMin).Aggregate(System.Numerics.Vector3.Min),
                BoundsMax = pieces.Select(p => p.Built.Mesh.Drawable.BoundsMax).Aggregate(System.Numerics.Vector3.Max),
            };
            combined.Shaders.AddRange(first0.Drawable.Shaders);
            combined.Lods[0].AddRange(geometries);
            var mesh = first0 with { Drawable = combined, Materials = [.. pieces.SelectMany(p => p.Built.Mesh.Materials)] };
            // Its own normal map only for a part of one drawable and one colour map (an atlas has no normal map to match).
            var (normalFile, normalName) = pieces is [var single] && maps.Count <= 1 ? (single.Built.NormalFile, single.Built.NormalName) : (null, null);
            if (normalFile == null && options.Textures.NormalMaps == Gta6PortNormalMaps.Own && pieces.Any(p => p.Built.NormalFile != null))
                log.Add($"{target}: its colour maps were put side by side; the legacy normal map is used.");

            progress?.Report(new($"Building {label} into {target}", 0.05 + 0.9 * done++ / Math.Max(1, total)));
            var (archiveName, archive, entries) = Gta6AddonParts.FindPart(packs, target);
            string? albedo = null, normal = null;
            using (archive)
            {
                // A preview shows each part as the game does up close: its main entry only.
                var built = entries.Select(entry => (Entry: entry, Name: Gta6AddonParts.EntryName(archive, entry, target))).ToList();
                if (preview && built.Where(b => !b.Name.EndsWith("+hi", StringComparison.Ordinal) && !b.Name.EndsWith("+lo", StringComparison.Ordinal))
                    .Take(1).ToList() is [var main])
                    built = [main];
                else if (preview)
                    built = [.. built.Take(1)];
                foreach (var (entry, entryName) in built)
                {
                    string variant = entryName.EndsWith("+hi", StringComparison.Ordinal) ? "+hi" : entryName.EndsWith("+lo", StringComparison.Ordinal) ? "+lo" : "";
                    var replaced = Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables[0];
                    var (templateData, templateFlags, templateKind) = Template(variant);
                    var conversion = Gta6PedPartConverter.Convert(templateData, templateFlags, templateKind, mesh.Drawable, mesh.Skeleton, body,
                        new Gta6PedPartOptions
                        {
                            Retarget = options.Fit.Retarget,
                            KeepToTemplateRegion = options.Mesh.KeepToTemplateRegion,
                            FitOverTemplate = options.Mesh.FitOverTemplate,
                            TransferWeights = options.Mesh.TransferWeights,
                            UniformTemplateElements = options.Mesh.UniformTemplateElements,
                            Simplify = options.Mesh.Simplify,
                            Replaced = replaced,
                            Name = replaced.Name,
                            Diffuse = diffuse == null ? null : diffuse with { Name = Gta6AddonParts.EmbeddedTextureName(target, diffuse.Name) },
                        });
                    var check = Gta6DrawableFile.Load(conversion.Data, conversion.ResourceFlags, conversion.Kind);
                    if (check.Issues.Count > 0)
                        throw new InvalidDataException($"{entryName}: the built part does not read back cleanly ({string.Join("; ", check.Issues)}).");
                    string file = $"parts/{entryName}.zdd";
                    files[file] = conversion.Data;
                    manifest.Parts.Add(new Gta6PackPart(archiveName, entryName, file, conversion.ResourceFlags, conversion.Kind, conversion.Vertices, conversion.Triangles));
                    log.Add($"{label} -> {archiveName}/{entryName}: {conversion.Vertices:N0} vertices, {conversion.Triangles:N0} triangles");
                }
            }
            if (diffuse != null)
            {
                albedo = Gta6AddonParts.EmbeddedTextureName(target, diffuse.Name);
                AddTexture(albedo, diffusePixels!, diffuse.Width, diffuse.Height, false, archiveName);
            }
            switch (preview ? (Gta6PortNormalMaps)(-1) : options.Textures.NormalMaps)
            {
                case Gta6PortNormalMaps.Own when normalFile != null:
                    var normalSource = Drawable.LoadAll(File.ReadAllBytes(normalFile), Path.GetFileName(normalFile))[0].EmbeddedTextures!.Textures
                        .First(t => string.Equals(t.Name, normalName, StringComparison.OrdinalIgnoreCase));
                    normal = Gta6AddonParts.EmbeddedTextureName(target, normalName!);
                    AddTexture(normal, Gta6AddonParts.NormalPixels(normalSource), normalSource.Width, normalSource.Height, true, archiveName);
                    break;
                case Gta6PortNormalMaps.Flat:
                    var flat = Gta6AddonParts.FlatNormalTexture();
                    normal = Gta6AddonParts.FlatNormal;
                    AddTexture(normal, flat.Bgra, flat.Width, flat.Height, true, archiveName);
                    break;
            }
            if (albedo != null)
                manifest.Kit.Add(new Gta6PackKitPart(target, albedo, normal, options.Textures.Material));
            else
                log.Add($"{label}: no colour map found; {target} keeps the donor's textures.");
        }
        return (manifest, files, log);
    }

    /// <summary>Every step: import, fit, build the pack and, when <paramref name="modsFolder"/> is given, install it.</summary>
    public static async Task<IReadOnlyList<string>> PortAsync(Gta6PortOptions options, string gameFolder, Rpf9Keys keys, string work, string blender,
        string packPath, string? modsFolder, Action<string> log, IProgress<Gta6ImportProgress>? progress = null, CancellationToken cancellation = default)
    {
        if (!await FitAllAsync(options, gameFolder, keys, work, blender, log, Scale(progress, 0, 0.3), cancellation).ConfigureAwait(false))
            log("The model was fitted for the preview already: Blender is skipped.");
        var lines = new List<string>();
        lines.AddRange(await Task.Run(() => BuildPack(options, gameFolder, keys, work, packPath, Scale(progress, 0.3, 0.7), cancellation), cancellation).ConfigureAwait(false));
        if (modsFolder != null)
            lines.AddRange(await Task.Run(() => Gta6AddonInstaller.Install(packPath, gameFolder, modsFolder, keys, Scale(progress, 0.7, 1), cancellation), cancellation).ConfigureAwait(false));
        return lines;
    }

    static IProgress<Gta6ImportProgress>? Scale(IProgress<Gta6ImportProgress>? progress, double from, double to) =>
        progress == null ? null : new Relay(value => progress.Report(value with { Fraction = from + (to - from) * value.Fraction }));

    sealed class Relay(Action<Gta6ImportProgress> report) : IProgress<Gta6ImportProgress>
    {
        public void Report(Gta6ImportProgress value) => report(value);
    }

    // ------------------------------------------------------------------ pixels

    static (byte[] Bgra, int Width, int Height)? ReadRaw(string path)
    {
        if (!File.Exists(path))
            return null;
        var data = File.ReadAllBytes(path);
        int width = BinaryPrimitives.ReadInt32LittleEndian(data), height = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        return (data[8..], width, height);
    }

    // Halves a texture until its larger side is at most maxSize.
    static (byte[] Bgra, int Width, int Height) Fit(byte[] bgra, int width, int height, int maxSize)
    {
        while (maxSize > 0 && Math.Max(width, height) > maxSize && width > 1 && height > 1)
        {
            int w = width / 2, h = height / 2;
            var half = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    for (int c = 0; c < 4; c++)
                        half[(y * w + x) * 4 + c] = (byte)((bgra[((2 * y) * width + 2 * x) * 4 + c] + bgra[((2 * y) * width + 2 * x + 1) * 4 + c] +
                            bgra[((2 * y + 1) * width + 2 * x) * 4 + c] + bgra[((2 * y + 1) * width + 2 * x + 1) * 4 + c] + 2) / 4);
            (bgra, width, height) = (half, w, h);
        }
        return (bgra, width, height);
    }

    // The average colour (0xAABBGGRR) the texture registry records.
    static uint Average(byte[] bgra)
    {
        long b = 0, g = 0, r = 0;
        for (int i = 0; i < bgra.Length; i += 4)
            (b, g, r) = (b + bgra[i], g + bgra[i + 1], r + bgra[i + 2]);
        long n = Math.Max(1, bgra.Length / 4);
        return 0xFF000000u | (uint)(b / n) << 16 | (uint)(g / n) << 8 | (uint)(r / n);
    }
}
