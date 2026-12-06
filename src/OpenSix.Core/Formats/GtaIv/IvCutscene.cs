using System.Globalization;
using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record IvCutsceneParticipant(int Id, string Model, string Clip, string? SecondaryClip)
{
    public bool IsPlayer => Model.Equals("player", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<IvCutsceneVariation> Variations { get; init; } = [];
}

public sealed record IvCutsceneMotion(float Duration, WadActorAnimation? Skeleton, WadModelMotion? Model)
{
    public IReadOnlyList<WadUvAnimation> MaterialAnimations { get; init; } = [];
}

public sealed record IvCutsceneSection(string AnimationDictionary, string? CameraClip, float? DeclaredDuration,
    Vector3? Offset, string? AnimationRange, IReadOnlyList<IvCutsceneParticipant> Participants)
{
    public string WadName => AnimationDictionary + ".wad";
    public string? AudioName { get; init; }

    public WadAnimation? FindClip(WadFile dictionary, string? name)
    {
        if (name == null)
            return null;
        uint hash = GtaHash.JoaatUtf16(name);
        return dictionary.Animations.FirstOrDefault(animation => animation.Hash == hash);
    }

    public IvCutsceneMotion BindMotion(WadFile dictionary, IvCutsceneParticipant participant, Skeleton? skeleton, int shaderCount = 0)
    {
        var first = FindClip(dictionary, participant.Clip);
        var last = FindClip(dictionary, participant.SecondaryClip);
        if (ReferenceEquals(first, last))
            last = null;
        if (first != null && last != null && dictionary.CompareCutsceneClipOrder(first, last) > 0)
            (first, last) = (last, first);

        var materials = BindMaterials(dictionary, participant, shaderCount, first != null || last != null);
        float duration = Math.Max(first?.Duration ?? 0, last?.Duration ?? 0);
        if (materials.Count > 0)
            duration = Math.Max(duration, materials.Max(material => material.Animation.Duration));
        return new IvCutsceneMotion(duration,
            WadActorAnimation.Overlay(BindSkeleton(first), BindSkeleton(last)),
            WadModelMotion.Overlay(BindModel(first), BindModel(last)))
            { MaterialAnimations = materials };

        WadActorAnimation? BindSkeleton(WadAnimation? animation) => animation != null && skeleton is { Bones.Count: > 0 }
            ? dictionary.BindActor(animation, skeleton) : null;
        WadModelMotion? BindModel(WadAnimation? animation) => animation == null ? null : WadModelMotion.Bind(dictionary, animation);
    }

    static IReadOnlyList<WadUvAnimation> BindMaterials(WadFile dictionary, IvCutsceneParticipant participant, int shaderCount,
        bool hasOrdinaryClip)
    {
        if (shaderCount <= 0)
            return [];
        var byShader = new Dictionary<int, WadUvAnimation>();
        foreach (var clip in dictionary.Animations)
        {
            int index = WadUvAnimation.FindShaderIndex(clip, participant.Clip);
            if (index < 0 && participant.SecondaryClip is { } secondary)
                index = WadUvAnimation.FindShaderIndex(clip, secondary);
            if (index < 0 || index >= shaderCount)
                continue;
            try
            {
                if (WadUvAnimation.Bind(dictionary, clip, index) is { } material &&
                    (!byShader.TryGetValue(index, out var prior) || dictionary.CompareCutsceneClipOrder(prior.Animation, clip) < 0))
                    byShader[index] = material;
            }
            catch (InvalidDataException) when (hasOrdinaryClip) { }
        }
        return Array.AsReadOnly(byShader.Values.ToArray());
    }
}

public sealed record IvCutsceneEpisode(string CutsArchive, IReadOnlyList<string> PropArchives, WadPlayerActor Player,
    IReadOnlyList<IvCutsceneAudioSource> AudioSources)
{
    public string Name { get; init; } = "";
}
public sealed record IvCutsceneProp(Drawable Model, string ArchivePath, string? TexturePath)
{
    public bool AssembledComponents { get; init; }
    public bool UsesSharedVehicleTextures { get; init; }
    public IvCutsceneOutfit? Outfit { get; init; }
}

public sealed record IvCutsceneDocument(IReadOnlyList<IvCutsceneSection> Sections, IReadOnlyList<IvCutsceneCamcorderCue> CamcorderCues);

public static class IvCutscene
{
    const string TextHeader = "[CUTSCENE_HEADER]";
    static readonly IvCutsceneAudioSource BaseAudio = new("pc/audio/Sfx/cutscenes.rpf", "CUTSCENES");

    public static IReadOnlyList<IvCutsceneEpisode> Episodes { get; } = Array.AsReadOnly<IvCutsceneEpisode>(
    [
        new("pc/anim/cuts.img", Array.AsReadOnly<string>(
            ["pc/anim/cutsprops.img", "pc/models/cdimages/componentpeds.img", "pc/models/cdimages/vehicles.img"]), WadActorModels.Players[0],
            Array.AsReadOnly([BaseAudio])) { Name = "GTA IV" },
        new("TLAD/pc/anim/cuts.img", Array.AsReadOnly<string>(
            ["TLAD/pc/anim/cutsprops.img", "TLAD/pc/models/cdimages/componentpeds.img", "TLAD/pc/models/cdimages/vehicles.img",
                "pc/anim/cutsprops.img", "pc/models/cdimages/componentpeds.img", "pc/models/cdimages/vehicles.img"]),
            WadActorModels.Players[1] with { Models = WadActorModels.Players[0].Models },
            Array.AsReadOnly([new IvCutsceneAudioSource("TLAD/pc/audio/sfx/EP1_SFX.rpf", "EP1_SFX"), BaseAudio]))
            { Name = "The Lost and Damned" },
        new("TBoGT/pc/anim/cuts.img", Array.AsReadOnly<string>(
            ["pc/anim/cutsprops.img", "TBoGT/pc/anim/cutsprops.img", "pc/models/cdimages/vehicles.img", "TBoGT/pc/models/cdimages/vehicles.img",
                "pc/models/cdimages/componentpeds.img", "TBoGT/pc/models/cdimages/componentpeds.img"]), WadActorModels.Players[2],
            Array.AsReadOnly([new IvCutsceneAudioSource("TBoGT/pc/audio/sfx/EP2_SFX.rpf", "EP2_SFX"), BaseAudio]))
            { Name = "The Ballad of Gay Tony" },
    ]);

    public static bool HasTextHeader(Stream file)
    {
        using var text = new StreamReader(file, Encoding.Latin1, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (text.ReadLine() is { } row)
        {
            var line = row.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '#')
                continue;
            return line.Equals(TextHeader, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public static IReadOnlyList<IvCutsceneSection> Load(byte[] file)
        => LoadDocument(file).Sections;

    public static IvCutsceneDocument LoadDocument(byte[] file)
    {
        using var stream = new MemoryStream(file, writable: false);
        using var text = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        var sections = new List<IvCutsceneSection>();
        var variations = new List<IvCutsceneVariation>();
        var camcorder = new List<IvCutsceneCamcorderCue>();
        List<string>? body = null;
        bool hasHeader = false, readingVariations = false, readingCamcorder = false;
        int number = 0, firstSection = 0;
        while (text.ReadLine() is { } row)
        {
            number++;
            string line = row.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            switch (line.ToUpperInvariant())
            {
                case TextHeader:
                    if (body != null || readingVariations || readingCamcorder)
                        throw IncompleteSection(number);
                    AttachVariations();
                    hasHeader = true;
                    break;
                case "[SECTION_START]" when hasHeader:
                    if (body != null || readingVariations || readingCamcorder)
                        throw IncompleteSection(number);
                    body = [];
                    break;
                case "[SECTION_END]" when body != null:
                    sections.Add(ReadSection(body, sections.Count + 1));
                    body = null;
                    break;
                case "[VARIATION]" when hasHeader && body == null && !readingCamcorder:
                    readingVariations = true;
                    break;
                case "[/VARIATION]" when body == null:
                    readingVariations = false;
                    break;
                case "[CAMCORDER]" when hasHeader && body == null && !readingVariations:
                    if (readingCamcorder)
                        throw IncompleteSection(number);
                    readingCamcorder = true;
                    break;
                case "[/CAMCORDER]" when body == null:
                    readingCamcorder = false;
                    break;
                default:
                    if (body != null)
                        body.Add(line);
                    else if (readingVariations)
                        variations.Add(IvCutsceneVariation.Parse(line, number));
                    else if (readingCamcorder)
                        camcorder.Add(IvCutsceneCamcorderCue.Parse(line, number));
                    break;
            }
        }
        if (body != null || readingVariations || readingCamcorder)
            throw IncompleteSection(number);
        if (sections.Count == 0)
            throw new InvalidDataException("The GTA IV CUT file has no complete cutscene sections.");
        AttachVariations();
        return new IvCutsceneDocument(sections.AsReadOnly(), camcorder.AsReadOnly());

        void AttachVariations()
        {
            if (variations.Count != 0)
            {
                var byParticipant = variations.ToLookup(variation => variation.ParticipantId);
                for (int i = firstSection; i < sections.Count; i++)
                {
                    sections[i] = sections[i] with
                    {
                        Participants = Array.AsReadOnly(sections[i].Participants.Select(participant =>
                        {
                            var rows = byParticipant[participant.Id].ToArray();
                            return rows.Length == 0 ? participant : participant with { Variations = Array.AsReadOnly(rows) };
                        }).ToArray()),
                    };
                }
                variations.Clear();
            }
            firstSection = sections.Count;
        }
    }

    public static IvCutsceneProp LoadProp(string gameFolder, IvCutsceneEpisode episode, IvCutsceneParticipant participant,
        Func<string, LegacyArchive> open, Func<uint, string?>? resolveName = null)
    {
        foreach (string relative in episode.PropArchives)
        {
            string path = Path.Combine(gameFolder, relative);
            if (!File.Exists(path))
                continue;
            using var archive = open(path);
            LegacyArchiveEntry? Find(string ext) => archive.Entries.FirstOrDefault(entry => !entry.IsArchive && !entry.IsDirectory &&
                entry.Path.Equals(participant.Model + ext, StringComparison.OrdinalIgnoreCase));
            if (Find(".wdd") is { } ped)
            {
                var (actor, outfit) = WadActorModels.ReadCutsceneActor(participant, archive.Extract(ped), resolveName);
                return new IvCutsceneProp(actor, path, Find(".wtd")?.Path) { AssembledComponents = true, Outfit = outfit };
            }
            if ((Find(".wdr") ?? Find(".wft")) is not { } item)
                continue;
            byte[] bytes = archive.Extract(item);
            bool fragment = item.Path.EndsWith(".wft", StringComparison.OrdinalIgnoreCase);
            var model = fragment ? WftFragment.Load(bytes, item.Path) :
                WftFragment.LoadDrawables(bytes, item.Path).Single();
            return new IvCutsceneProp(model, path, Find(".wtd")?.Path)
            {
                UsesSharedVehicleTextures = fragment && model.Skeleton?.Bones.FirstOrDefault()?.Name is "chassis" or "bodyshell",
            };
        }
        throw new InvalidDataException($"{participant.Model} is missing from the episode's cutscene model archives.");
    }

    public static string? FindSharedVehicleTextureArchive(string gameFolder, IvCutsceneEpisode episode,
        Func<string, LegacyArchive> open)
    {
        // The CUT loader retains the last registered prop archive containing the pair.
        foreach (string relative in episode.PropArchives.Reverse())
        {
            string path = Path.Combine(gameFolder, relative);
            if (!File.Exists(path))
                continue;
            try
            {
                using var archive = open(path);
                if (WftFragment.SharedVehicleTextureNames.All(name => archive.Entries.Any(entry => !entry.IsDirectory &&
                    entry.Path.Equals(name, StringComparison.OrdinalIgnoreCase))))
                    return path;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                NotSupportedException or OverflowException)
            {
                // An unavailable optional texture archive does not remove the vehicle from the scene.
            }
        }
        return null;
    }

    static IvCutsceneSection ReadSection(IReadOnlyList<string> body, int section)
    {
        string? wad = null, camera = null, range = null, audio = null;
        float? duration = null;
        Vector3? offset = null;
        string? field = null;
        var participants = new List<IvCutsceneParticipant>();
        foreach (string line in body)
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                field = line.ToUpperInvariant() switch
                {
                    "[ANIM]" => "ANIM", "[CAMERA]" => "CAMERA", "[ANIMRANGE]" => "ANIMRANGE", "[DURATION]" => "DURATION",
                    "[OFFSET]" => "OFFSET", "[MODELS]" => "MODELS", "[AUDIO]" => "AUDIO", _ => null,
                };
                continue;
            }
            switch (field)
            {
                case "ANIM":
                    wad = AssetName(line, section);
                    break;
                case "CAMERA":
                    camera = AssetName(line, section);
                    break;
                case "ANIMRANGE":
                    range = line;
                    break;
                case "AUDIO":
                    audio = line.Trim('"').Replace('\\', '/');
                    break;
                case "DURATION":
                    duration = ReadNumber(line, section);
                    if (duration < 0)
                        throw new InvalidDataException($"Cutscene section {section} has a negative duration.");
                    break;
                case "OFFSET":
                    var xyz = Fields(line);
                    if (xyz.Length != 3)
                        throw new InvalidDataException($"Cutscene section {section} has an invalid offset.");
                    offset = new Vector3(ReadNumber(xyz[0], section), ReadNumber(xyz[1], section), ReadNumber(xyz[2], section));
                    break;
                case "MODELS":
                    var columns = Fields(line);
                    if (columns.Length < 3 || !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                        throw new InvalidDataException($"Cutscene section {section} has an invalid model row.");
                    participants.Add(new IvCutsceneParticipant(id, AssetName(columns[1], section), AssetName(columns[2], section),
                        columns.Length > 3 ? AssetName(columns[3], section) : null));
                    break;
            }
        }
        if (wad == null)
            throw new InvalidDataException($"Cutscene section {section} has no animation dictionary name.");
        return new IvCutsceneSection(wad, camera, duration, offset, range, participants.AsReadOnly()) { AudioName = audio };
    }

    static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static string AssetName(string value, int section)
    {
        value = value.Trim('"');
        if (value.Length == 0 || value.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || value.Any(char.IsWhiteSpace))
            throw new InvalidDataException($"Cutscene section {section} contains an invalid resource name.");
        return value;
    }

    static float ReadNumber(string value, int section) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number)
            ? number : throw new InvalidDataException($"Cutscene section {section} contains an invalid number.");

    static InvalidDataException IncompleteSection(int line) => new($"Unterminated cutscene section near line {line}.");
}
