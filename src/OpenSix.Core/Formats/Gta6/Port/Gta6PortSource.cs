using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

public enum Gta6PortSourceKind
{
    /// <summary>Nothing usable was found.</summary>
    None,
    /// <summary>Model packs (<c>.o6ped</c>) to install.</summary>
    Packs,
    /// <summary>GTA V peds (component files, single-file peds, dlc.rpf contents), each normalised into its own folder.</summary>
    Peds,
    /// <summary>A model file (FBX, OBJ, glTF) to import with Blender.</summary>
    Model,
}

/// <summary>
/// A GTA V ped found in what was dropped, normalised into <see cref="Folder"/>: its skeleton (one .yft) and either its
/// component files (<c>head_000_r.ydd</c>, <c>head_diff_000_a_whi.ytd</c>...) or, for a single-file ped, the one
/// <see cref="Dictionary"/> (.ydd holding every component) and its .ytd.
/// </summary>
public sealed record Gta6FoundPed(string Name, string Folder, string? Dictionary);

public sealed record Gta6PreparedSource(Gta6PortSourceKind Kind, IReadOnlyList<Gta6FoundPed> Peds, IReadOnlyList<string> Files, IReadOnlyList<string> Notes);

/// <summary>
/// What the model porter can take, from whatever is dropped on it: GTA V ped folders in either layout (a file per
/// component, as in GTA V's own peds; or one .ydd/.ytd/.yft per model, as many add-on peds ship), loose ped files, dlc.rpf
/// packs (their archives extracted), model files (FBX/OBJ/glTF) and model packs. Peds are copied into
/// <c>&lt;work&gt;/sources/&lt;ped&gt;</c>, one folder each with only its own skeleton (Blender's GTA V importer takes the
/// first .yft of a folder).
/// </summary>
public static class Gta6PortSource
{
    static readonly string[] Kinds = ["head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib"];
    static readonly Regex Component = new(@"^(?:(?<ped>.+)\^)?(?<name>(?:head|berd|hair|uppr|lowr|hand|feet|teef|accs|task|decl|jbib)_\d{3}_[a-z])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex ComponentTexture = new(@"^(?:(?<ped>.+)\^)?(?<name>(?:head|berd|hair|uppr|lowr|hand|feet|teef|accs|task|decl|jbib)_(?:diff|normal|spec)_\d{3}.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>The model files the porter imports (through Blender), rigged or not.</summary>
    public static readonly string[] ModelExtensions = [".fbx", ".glb", ".gltf", ".vrm", ".blend", ".obj", ".dae", ".usd", ".usda", ".usdc", ".usdz", ".3ds", ".ply", ".stl"];
    /// <summary>The model files Blender no longer imports: OpenSix reads them into a .blend first (import_legacy.py).</summary>
    public static readonly string[] LegacyExtensions = [".dae", ".3ds"];
    static readonly string[] PedExtensions = [".ydd", ".ytd", ".yft", ".ymt"];

    static Dictionary<uint, string>? componentNames;

    /// <summary>The GTA V component name (<c>uppr_001_u</c>) a drawable dictionary hash stands for, if it is one.</summary>
    public static string? ComponentName(uint hash)
    {
        if (componentNames == null)
        {
            var names = new Dictionary<uint, string>();
            foreach (string kind in Kinds)
                for (int number = 0; number < 200; number++)
                    foreach (char suffix in "ur")
                    {
                        string name = $"{kind}_{number:000}_{suffix}";
                        names.TryAdd(GtaHash.Joaat(name), name);
                    }
            componentNames = names;
        }
        return componentNames.GetValueOrDefault(hash);
    }

    /// <summary>Works out what <paramref name="dropped"/> (files and folders) holds and prepares it in <paramref name="work"/>.</summary>
    public static Gta6PreparedSource Prepare(IReadOnlyList<string> dropped, string work, GtaVKeys? gtavKeys = null)
    {
        var notes = new List<string>();
        var packs = dropped.Where(p => File.Exists(p) && p.EndsWith(Gta6ModelPack.Extension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (packs.Count > 0)
            return new Gta6PreparedSource(Gta6PortSourceKind.Packs, [], packs, [$"{packs.Count} model pack(s) to install."]);
        var model = dropped.FirstOrDefault(p => File.Exists(p) && ModelExtensions.Contains(Path.GetExtension(p).ToLowerInvariant()));
        if (model != null)
            return new Gta6PreparedSource(Gta6PortSourceKind.Model, [], [model], [$"A model file: {Path.GetFileName(model)} (imported with Blender; its skeleton is matched to GTA V's by its bones' names, or made when it has none)."]);

        // Everything else: gather the ped files (archives extracted) into one place, then find the peds.
        string gathered = Path.Combine(work, "dropped");
        if (Directory.Exists(gathered))
            Directory.Delete(gathered, recursive: true);
        Directory.CreateDirectory(gathered);
        foreach (string path in dropped)
        {
            if (Directory.Exists(path))
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    Gather(file, Path.Combine(gathered, Path.GetRelativePath(Path.GetDirectoryName(path.TrimEnd('\\', '/'))!, Path.GetDirectoryName(file)!)), gtavKeys, notes);
            else if (File.Exists(path))
                Gather(path, gathered, gtavKeys, notes);
        }
        var peds = FindPeds(gathered, Path.Combine(work, "sources"), notes);
        notes.Add(peds.Count == 0 ? "No GTA V ped was found (a ped needs its .yft skeleton and .ydd parts)."
            : $"{peds.Count} ped(s) found: {string.Join(", ", peds.Select(p => p.Name))}.");
        return new Gta6PreparedSource(peds.Count > 0 ? Gta6PortSourceKind.Peds : Gta6PortSourceKind.None, peds, [], notes);
    }

    // Copies a ped file into the gathering folder, or extracts a mod's or GTA V archive's ped files there (nested archives too).
    static void Gather(string file, string into, GtaVKeys? keys, List<string> notes)
    {
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (Gta6ModArchive.IsArchive(file))
        {
            try
            {
                Gta6ModArchive.Unpacked(file, folder =>
                {
                    foreach (string inner in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                        Gather(inner, Path.Combine(into, Path.GetFileNameWithoutExtension(file), Path.GetRelativePath(folder, Path.GetDirectoryName(inner)!)), keys, notes);
                });
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
            {
                notes.Add($"{Path.GetFileName(file)} could not be read: {error.Message}");
            }
            return;
        }
        if (PedExtensions.Contains(extension))
        {
            Directory.CreateDirectory(into);
            File.Copy(file, Path.Combine(into, Path.GetFileName(file)), overwrite: true);
        }
        else if (extension == ".rpf")
        {
            try
            {
                using var archive = Rpf7Archive.Open(file, keys);
                int count = Extract(archive, Path.Combine(into, Path.GetFileNameWithoutExtension(file)));
                notes.Add($"{Path.GetFileName(file)}: {count} ped file(s) extracted.");
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or InvalidOperationException)
            {
                notes.Add($"{Path.GetFileName(file)} could not be read: {error.Message}");
            }
        }
    }

    internal static int Extract(Rpf7Archive archive, string into)
    {
        int count = 0;
        foreach (var entry in archive.Entries.OfType<Rpf7BinaryFile>())
        {
            string target = Path.Combine(into, entry.Path.Replace('/', '\\'));
            if (Rpf7Archive.IsArchiveName(entry.Name))
            {
                using var nested = archive.OpenNested(entry);
                count += Extract(nested, Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(entry.Name)));
            }
            else if (PedExtensions.Contains(Path.GetExtension(entry.Name).ToLowerInvariant()))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, archive.Extract(entry));
                count++;
            }
        }
        foreach (var entry in archive.Entries.OfType<Rpf7ResourceFile>())
        {
            if (!PedExtensions.Contains(Path.GetExtension(entry.Name).ToLowerInvariant()))
                continue;
            string target = Path.Combine(into, entry.Path.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, archive.Extract(entry));
            count++;
        }
        return count;
    }

    /// <summary>
    /// The peds under <paramref name="root"/>, each copied into its own folder under <paramref name="sources"/>: a skeleton
    /// (.yft) with the component files beside it, in a folder named after it, or streamed as <c>ped^component</c>; or a
    /// single-file ped (a .ydd with several components, its .ytd and .yft of the same name).
    /// </summary>
    public static IReadOnlyList<Gta6FoundPed> FindPeds(string root, string sources, List<string>? notes = null)
    {
        var found = new List<Gta6FoundPed>();
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList();
        var skeletons = files.Where(f => f.EndsWith(".yft", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (string yft in skeletons)
        {
            string ped = Path.GetFileNameWithoutExtension(yft);
            string folder = Path.GetDirectoryName(yft)!;
            // Single-file: <ped>.ydd beside it whose drawables are several components.
            string dictionary = Path.Combine(folder, ped + ".ydd");
            if (File.Exists(dictionary) && !Component.IsMatch(ped))
            {
                string target = Prepared(sources, ped);
                foreach (string extension in PedExtensions)
                    if (File.Exists(Path.Combine(folder, ped + extension)))
                        File.Copy(Path.Combine(folder, ped + extension), Path.Combine(target, ped + extension), overwrite: true);
                found.Add(new Gta6FoundPed(ped, target, ped + ".ydd"));
                continue;
            }
            // Components: in a folder named after the ped (next to the .yft or the .yft inside it), or streamed ped^name.
            var components = files.Where(f =>
            {
                string name = Path.GetFileNameWithoutExtension(f);
                var match = Component.Match(name);
                var texture = ComponentTexture.Match(name);
                if (!match.Success && !texture.Success)
                    return false;
                string prefix = (match.Success ? match : texture).Groups["ped"].Value;
                string directory = Path.GetDirectoryName(f)!;
                return prefix.Length > 0 ? string.Equals(prefix, ped, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(Path.GetFileName(directory), ped, StringComparison.OrdinalIgnoreCase) || string.Equals(directory, folder, StringComparison.OrdinalIgnoreCase);
            }).ToList();
            if (!components.Any(f => f.EndsWith(".ydd", StringComparison.OrdinalIgnoreCase)))
                continue;
            string into = Prepared(sources, ped);
            File.Copy(yft, Path.Combine(into, ped + ".yft"), overwrite: true);
            foreach (string file in components)
            {
                string name = Path.GetFileName(file);
                int caret = name.IndexOf('^');
                File.Copy(file, Path.Combine(into, caret >= 0 ? name[(caret + 1)..] : name), overwrite: true);
            }
            found.Add(new Gta6FoundPed(ped, into, null));
        }
        // Component files with no skeleton of their own: one ped, if a single skeleton is around.
        if (found.Count == 0 && files.Any(f => Component.IsMatch(Path.GetFileNameWithoutExtension(f))) && skeletons.Count == 0)
            notes?.Add("The ped files have no .yft skeleton: add the ped's .yft (its model) to the drop.");
        return found.DistinctBy(p => p.Name).ToList();
    }

    static string Prepared(string sources, string ped)
    {
        string target = Path.Combine(sources, ped);
        if (Directory.Exists(target))
            Directory.Delete(target, recursive: true);
        Directory.CreateDirectory(target);
        return target;
    }

    // ------------------------------------------------------------------ suggested settings

    /// <summary>
    /// The template peds the porter offers to port onto (each one outfit of one set of parts), with their body and what they
    /// are like; the first of each body is the one suggested. Any other ped of one outfit can be typed in.
    /// </summary>
    public static readonly IReadOnlyList<Gta6DonorChoice> DonorChoices =
    [
        new("ex_dtchdt_m_00", "male", "own textures work, recommended"),
        new("ex_discowmls_m_00", "male", "own textures (legacy kit), untested"),
        new("ex_dtchdt_m_03", "male", "own textures (legacy kit), untested"),
        new("cs_mandy", "female", "Mandy: textures come out dark (modular kit)"),
        new("ex_secrearo_f_00", "female", "modular kit"),
        new("ex_discowmls_f_00", "female", "modular kit"),
        new("ex_puzzepc_m_00", "male", "modular kit: textures come out dark"),
    ];

    /// <summary>
    /// Template peds for men: ex_dtchdt_m_00, whose kit gives each part a colour texture of its own (a legacy kit), so a
    /// model's own textures show as they are. Models built on a modular kit (ex_puzzepc_m_00, cs_mandy: parts share a
    /// tinted base texture) came out nearly black (2026-12-13). The template's outfit scale (1.11 here) is not taken: every
    /// model's outfit is written at scale 1 (Gta6AddonPeds.OwnOutfits).
    /// </summary>
    public static readonly IReadOnlyList<string> DonorCandidates = ["ex_dtchdt_m_00"];

    /// <summary>Template peds for women: Mandy. No female ped has a legacy kit, so women still come out dark (open).</summary>
    public static readonly IReadOnlyList<string> FemaleDonorCandidates = ["cs_mandy"];

    /// <summary>
    /// Port options for a found ped, ready to go: its name, the first drawable of each kind (variant a), the scalp layer of
    /// layered hair, the first donor not taken by an installed pack, the parts mapped to the donor's.
    /// </summary>
    public static Gta6PortOptions Suggest(Gta6FoundPed ped, string gameFolder, Rpf9Keys keys, IEnumerable<Gta6InstalledPack> installed)
    {
        string name = ModelName(ped.Name);
        // The template only lends its outfit's layout (the model gets its own kit and parts), so any number of models
        // share one; a model installed before keeps its own.
        var options = new Gta6PortOptions
        {
            Name = name,
            Source = ped.Folder,
            SourceDictionary = ped.Dictionary,
            Body = FemaleName.IsMatch(ped.Name) || IsFemaleSkeleton(ped) ? "female" : "male",
        };
        options.Scale = SuggestedScale(ped, options.Body == "female");
        // A model installed before keeps its template, unless that is one no longer suggested (a reinstall moves it on).
        var candidates = options.Body == "female" ? FemaleDonorCandidates : DonorCandidates;
        options.Donor = installed.FirstOrDefault(p => p.Name == name && candidates.Contains(p.Donor))?.Donor ?? candidates[0];
        var seen = new HashSet<string>();
        foreach (var drawable in Gta6ModelPort.ScanSource(ped.Folder, ped.Dictionary))
        {
            // The first drawable of every component, as the ped wears them all at once: add-on peds often keep a torso, armour,
            // a cape or a helmet in accs/task/jbib (Ezio's torso, Kuuga's chest, Magneto's helmet were left out). Not decals,
            // drawn over another part's surface (an opaque copy would fight it).
            bool take = drawable.Kind != "decl" && seen.Add(drawable.Kind);
            options.Parts.Add(new Gta6PortPart
            {
                Drawable = drawable.Drawable,
                Variant = drawable.Variants[0],
                Enabled = take,
                Layers = drawable.Kind == "hair" && drawable.Layers > 1 && drawable.InnermostLayer >= 0 ? [drawable.InnermostLayer] : null,
            });
        }
        var donor = Gta6ModelPort.DonorInfo(gameFolder, keys, options.Donor, options.Body == "female");
        Gta6ModelPort.AutoMap(options, donor.Parts);
        return options;
    }

    static readonly Regex FemaleName = new(@"(^|_)f(_|$)|female", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A GTA V ped's height on its skeleton, head bone to foot (the men's skeleton 1.55 m, the women's 1.50 m); a skeleton
    // under 1.3 m or over 1.75 m is a character of its own build (a Minion: 0.82 m).
    const float MaleHeight = 1.55f, FemaleHeight = 1.50f, LeastHumanHeight = 1.3f, MostHumanHeight = 1.75f;

    /// <summary>
    /// Whether a GTA V ped is built on the female skeleton, which its name seldom says: the women's skeleton stands its head
    /// about 0.60 m over the pelvis, the men's 0.66 m (every GTA V ped's .yft carries one of the two). A skeleton of another
    /// size (a small character's own) says nothing either way: false.
    /// </summary>
    public static bool IsFemaleSkeleton(Gta6FoundPed ped) =>
        Measure(ped) is var (headOverPelvis, height) && height is >= LeastHumanHeight and <= MostHumanHeight && headOverPelvis < 0.63f;

    /// <summary>
    /// The size a ped should have in GTA VI (<see cref="Gta6PortOptions.Scale"/>): its skeleton's height over a GTA V ped's
    /// of that body, for a character of its own size (more than 15% off); otherwise 1. Every model is built on GTA VI's
    /// adult body, which stretches a small one to a grown-up's height. Kept within the outfit scales the game's own peds
    /// use (<see cref="LeastScale"/> to <see cref="MostScale"/>): a Minion installed at 0.53 came out full size (2026-12-14).
    /// </summary>
    public static float SuggestedScale(Gta6FoundPed ped, bool female)
    {
        if (Measure(ped) is not var (_, height) || height <= 0)
            return 1;
        float scale = height / (female ? FemaleHeight : MaleHeight);
        return MathF.Abs(scale - 1) <= 0.15f ? 1 : MathF.Round(Math.Clamp(scale, LeastScale, MostScale), 2);
    }

    /// <summary>The outfit scales kitped_definitions gives the game's own peds: 0.862 to 1.11 (33,688 outfits).</summary>
    public const float LeastScale = 0.86f, MostScale = 1.11f;

    // The head bone's height over the pelvis and over the feet, on the ped's .yft skeleton.
    static (float HeadOverPelvis, float Height)? Measure(Gta6FoundPed ped)
    {
        const ushort Head = 31086, Pelvis = 11816, LeftFoot = 14201;
        string? yft = new[] { ped.Name, ped.Dictionary is { } dictionary ? Path.GetFileNameWithoutExtension(dictionary) : null }
            .Where(n => n != null).Select(n => Path.Combine(ped.Folder, n + ".yft")).FirstOrDefault(File.Exists)
            ?? (Directory.Exists(ped.Folder) && Directory.GetFiles(ped.Folder, "*.yft") is [var only] ? only : null);
        if (yft == null)
            return null;
        try
        {
            var skeleton = Drawable.LoadAll(File.ReadAllBytes(yft), Path.GetFileName(yft)).Select(d => d.Skeleton)
                .FirstOrDefault(s => s is { Bones.Count: > 0 });
            if (skeleton?.FindByTag(Head) is not { } head || skeleton.FindByTag(Pelvis) is not { } pelvis || skeleton.FindByTag(LeftFoot) is not { } foot)
                return null;
            float z = head.Global.Translation.Z;
            return (z - pelvis.Global.Translation.Z, z - foot.Global.Translation.Z);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A spawnable model name made from a ped's file name (<c>Thor Infinity</c> -> <c>thor_infinity</c>).</summary>
    public static string ModelName(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9_]+", "_").Trim('_');
}

/// <summary>A template ped the porter offers (<see cref="Gta6PortSource.DonorChoices"/>): its model, body and what it is like.</summary>
public sealed record Gta6DonorChoice(string Model, string Body, string Note)
{
    public override string ToString() => Model;
}
