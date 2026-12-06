using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record IvMapAnimationEpisode(string Name, string? ContentPath);
public sealed record IvMapAnimationObject(string DefinitionPath, string Name, string AnimationName, string? DrawableDictionary,
    string? TextureDictionary)
{
    public string ArchivePath => Path.ChangeExtension(DefinitionPath, ".img");
    internal string? TextureParent { get; init; }
}

public sealed record IvMapAnimationPreview(Drawable Model, WadAnimation Animation, WadFile Dictionary,
    IReadOnlyList<LegacyArchiveEntry> TextureEntries)
{
    public WadAnimation? ObjectAnimation { get; init; } = Animation;
    public IReadOnlyList<WadUvAnimation> MaterialAnimations { get; init; } = [];
}

/// <summary>Resolves GTA IV PC map-object animations from registered ANIM and TANM definitions.</summary>
public static class IvMapAnimation
{
    public const string BaseManifest = "common/data/gta.dat";

    public static IReadOnlyList<IvMapAnimationEpisode> Episodes { get; } = Array.AsReadOnly<IvMapAnimationEpisode>(
        [new("GTA IV", null), new("The Lost and Damned", "TLAD/content.dat"), new("The Ballad of Gay Tony", "TBoGT/content.dat")]);

    public static IReadOnlyList<IvMapAnimationObject> LoadCatalog(string gameFolder, IvMapAnimationEpisode episode,
        CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(gameFolder);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var objects = new Dictionary<uint, IvMapAnimationObject>();
        // The native viewer indexes DLC definitions first and keeps the first model for each hash.
        foreach (string manifest in new[] { episode.ContentPath, BaseManifest }.OfType<string>())
        {
            string manifestPath = Path.Combine(root, manifest);
            if (!File.Exists(manifestPath))
                continue;
            using var input = ReadText(manifestPath);
            while (input.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string data = WithoutComment(line);
                int separator = data.IndexOfAny([' ', '\t']);
                if (separator < 0 || !data[..separator].Equals("IDE", StringComparison.OrdinalIgnoreCase) &&
                    !data[..separator].Equals("DELAYED_IDE", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? path = GetDefinitionPath(root, data[(separator + 1)..].Trim().Trim('"'));
                if (path == null || !paths.Add(path) || !File.Exists(path))
                    continue;
                using var ide = ReadText(path);
                foreach (var item in ReadDefinitions(ide, path, cancellationToken))
                    objects.TryAdd(GtaHash.JoaatUtf16(item.Name), item);
            }
        }
        return objects.Values.OrderBy(item => item.DefinitionPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static IEnumerable<IvMapAnimationObject> ReadDefinitions(TextReader input, string path, CancellationToken cancellationToken)
    {
        int fieldCount = 0;
        var objects = new List<IvMapAnimationObject>();
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (input.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string data = WithoutComment(line);
            if (data.Length == 0)
                continue;
            if (!data.Contains(','))
            {
                fieldCount = data.ToLowerInvariant() switch { "anim" => 17, "tanm" => 18, "txdp" => 2, _ => 0 };
                continue;
            }
            if (fieldCount == 0)
                continue;
            string[] fields = data.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != fieldCount)
                continue;
            if (fieldCount == 2)
            {
                if (AssetName(fields[0]) is { } child && AssetName(fields[1]) is { } parent)
                    parents.TryAdd(child, parent);
                continue;
            }
            string? model = AssetName(fields[0]);
            string? animation = AssetName(fields[2]);
            if (model == null || animation == null)
                continue;
            objects.Add(new IvMapAnimationObject(path, model, animation, AssetName(fields[16]), AssetName(fields[1])));
        }
        return objects.Select(item => item.TextureDictionary is { } texture
            ? item with { TextureParent = parents.GetValueOrDefault(texture) } : item);
    }

    public static IvMapAnimationPreview LoadPreview(LegacyArchive archive, IvMapAnimationObject item)
    {
        LegacyArchiveEntry? Find(string name) => archive.Entries.FirstOrDefault(entry => !entry.IsDirectory && !entry.IsArchive &&
            entry.Path.Equals(name, StringComparison.OrdinalIgnoreCase));

        string wadName = item.AnimationName + ".wad";
        var wadEntry = Find(wadName) ?? throw new InvalidDataException($"{wadName} is missing from {Path.GetFileName(item.ArchivePath)}.");
        var dictionary = WadFile.Load(archive.Extract(wadEntry));
        uint hash = GtaHash.JoaatUtf16(item.Name);
        var animation = dictionary.Animations.FirstOrDefault(clip => clip.Hash == hash);
        var materialClips = dictionary.Animations.Select(clip => (Clip: clip, Index: WadUvAnimation.FindShaderIndex(clip, item.Name)))
            .Where(material => material.Index >= 0).ToArray();
        if (animation == null && materialClips.Length == 0)
            throw new InvalidDataException($"{wadName} has no animation for {item.Name}.");

        string modelName = item.DrawableDictionary == null ? item.Name + ".wdr" : item.DrawableDictionary + ".wdd";
        var modelEntry = Find(modelName);
        if (modelEntry == null && item.DrawableDictionary == null)
            modelEntry = Find(item.Name + ".wft");
        if (modelEntry == null)
            throw new InvalidDataException($"The model for {item.Name} is missing from {Path.GetFileName(item.ArchivePath)}.");

        byte[] bytes = archive.Extract(modelEntry);
        Drawable model = Path.GetExtension(modelEntry.Path).ToLowerInvariant() switch
        {
            ".wdd" => WftFragment.LoadMapDrawable(bytes, item.Name, hash),
            ".wft" => WftFragment.Load(bytes, modelEntry.Path),
            _ => WftFragment.LoadDrawables(bytes, modelEntry.Path).Single(),
        };
        var textures = new[] { item.TextureDictionary, item.TextureParent }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => Find(name + ".wtd")).OfType<LegacyArchiveEntry>().ToArray();
        var materialAnimations = materialClips.Where(material => material.Index < model.Shaders.Count)
            .Select(material => BindMaterial(material.Clip, material.Index)).OfType<WadUvAnimation>()
            .DistinctBy(material => material.ShaderIndex).ToArray();
        var timeline = new[] { animation }.Concat(materialAnimations.Select(material => material.Animation)).OfType<WadAnimation>()
            .MaxBy(clip => clip.Duration) ?? throw new InvalidDataException($"{wadName} has no supported material animation for {item.Name}.");
        return new IvMapAnimationPreview(model, timeline, dictionary, textures)
        {
            ObjectAnimation = animation,
            MaterialAnimations = Array.AsReadOnly(materialAnimations),
        };

        WadUvAnimation? BindMaterial(WadAnimation clip, int index)
        {
            try { return WadUvAnimation.Bind(dictionary, clip, index); }
            catch (InvalidDataException) when (animation != null) { return null; }
        }
    }

    static StreamReader ReadText(string path) => new(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);

    static string WithoutComment(string line)
    {
        int comment = line.IndexOf('#');
        return (comment < 0 ? line : line[..comment]).Trim();
    }

    static string? AssetName(string name)
    {
        name = name.Trim('"');
        return name.Length == 0 || name.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 ? null : name;
    }

    static string? GetDefinitionPath(string root, string value)
    {
        string path = value.Replace('\\', '/');
        if (path.StartsWith("platform:/", StringComparison.OrdinalIgnoreCase))
            path = "pc/" + path[10..];
        else if (path.StartsWith("common:/", StringComparison.OrdinalIgnoreCase))
            path = "common/" + path[8..];
        if (!path.EndsWith(".ide", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(path) ||
            path.IndexOfAny([':', '\0']) >= 0 || path.Split('/').Any(part => part is ".." or "."))
            return null;
        return Path.GetFullPath(path, root);
    }
}

public static partial class WftFragment
{
    internal static Drawable LoadMapDrawable(byte[] file, string name, uint hash)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        GtaIvDrawableDictionary.RequireDrawableType(file);
        var entry = GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span)
            .FirstOrDefault(candidate => candidate.Hash == hash && candidate.Pointer != 0);
        if (entry.Pointer == 0)
            throw new InvalidDataException($"The drawable dictionary has no model named {name}.");
        return new Reader(system, graphics).ReadMapDrawable(entry.Pointer, name);
    }

    sealed partial class Reader
    {
        internal Drawable ReadMapDrawable(uint pointer, string name) => ReadDrawable(pointer, name);
    }
}
