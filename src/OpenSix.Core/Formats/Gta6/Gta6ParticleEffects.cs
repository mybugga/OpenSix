using System.Globalization;
using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A keyframe of a particle property: the time (0 to 1 over the life it is keyed on) and the value.</summary>
public readonly record struct Gta6Keyframe(float Time, Vector4 Value);

/// <summary>
/// A keyframed particle property (ptxKeyframeProp), named as GTA V names them (<c>ptxu_Size:m_whdMinKFP</c>); properties new
/// in GTA VI whose names are not known are shown by hash. Properties with no keyframes use the game's defaults.
/// </summary>
public sealed record Gta6KeyframeProperty(uint NameHash, IReadOnlyList<Gta6Keyframe> Keyframes)
{
    public string Name => Gta6ParticleEffects.PropertyName(NameHash);

    /// <summary>Where the property is in the resource.</summary>
    internal long Offset { get; init; }
}

/// <summary>An emitter of an effect rule (ptxEventEmitter): the emitter rule and the particle rule it plays.</summary>
public sealed record Gta6ParticleEventEmitter(string EmitterRule, string ParticleRule);

/// <summary>An effect (ptxEffectRule): what a script or the game plays by name.</summary>
public sealed record Gta6ParticleEffectRule(string Name, IReadOnlyList<Gta6ParticleEventEmitter> Emitters, IReadOnlyList<string> Evolutions,
    IReadOnlyList<Gta6KeyframeProperty> Properties)
{
    /// <summary>It starts over until it is stopped; otherwise it plays once. Read off the game's effects, not proven.</summary>
    public bool Loops { get; init; }

    /// <summary>The least and the most seconds its emitters run. Read off the game's effects, not proven.</summary>
    public (float Least, float Most) Duration { get; init; }

    /// <summary>
    /// The evolutions that something in the game has to set, such as a pressure or a vehicle's speed. An effect played
    /// without them may look different or not show at all. The camera's and the random ones the game sets itself.
    /// </summary>
    public IReadOnlyList<string> SetByTheGame => [.. Evolutions.Where(name => !name.StartsWith("cam", StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith("random", StringComparison.OrdinalIgnoreCase) && !name.Equals("LOD", StringComparison.OrdinalIgnoreCase))];
}

/// <summary>
/// The region an emitter spawns particles in (creation), sends them towards (target) or pulls them to (attractor). A
/// sampler domain spawns on the surface of a model of the dictionary's <c>drawablesamplers.rpf</c> drawable.
/// </summary>
public sealed record Gta6ParticleDomain(string Kind, string Shape, string? SamplerModel, IReadOnlyList<Gta6KeyframeProperty> Properties)
{
    /// <summary>A target that is counted from the point its particle is made at: all of them fly the same way.</summary>
    public bool FromPoint { get; init; }

    /// <summary>A target that turns and moves with the creation region.</summary>
    public bool FromCreation { get; init; }
}

/// <summary>An emitter (ptxEmitterRule): how many particles, where and for how long.</summary>
public sealed record Gta6ParticleEmitterRule(string Name, IReadOnlyList<Gta6ParticleDomain> Domains, IReadOnlyList<Gta6KeyframeProperty> Properties);

/// <summary>
/// A behaviour of a particle rule (ptxBehaviour): an update (<c>ptxu_</c>) or a draw (<c>ptxd_</c>) behaviour. The modifier
/// behaviours new in GTA VI name the modifier they apply.
/// </summary>
public sealed record Gta6ParticleBehaviour(string Type, string? Modifier, IReadOnlyList<Gta6KeyframeProperty> Properties);

/// <summary>A model a particle rule draws: its name and the joaat hash the dictionary's <c>.zdd</c> keys it by.</summary>
public sealed record Gta6ParticleModel(string Name, uint Hash);

/// <summary>
/// A particle (ptxParticleRule): its behaviours, the textures its shader samples (by their texture database hash; the
/// file keeps no texture names), the models it draws and the effects it spawns.
/// </summary>
public sealed record Gta6ParticleRule(string Name, IReadOnlyList<Gta6ParticleBehaviour> Behaviours, IReadOnlyList<ulong> Textures,
    IReadOnlyList<Gta6ParticleModel> Models, IReadOnlyList<string> SpawnedEffects);

/// <summary>
/// A GTA VI (Xbox Series) particle effect dictionary (ptxFxList): an RPF9 resource of type 72 (<c>.zpt</c>) in
/// <c>data/effects/ptfx/fxlists.rpf</c>. Unlike GTA V's <c>.ypt</c>, it embeds no textures or models: textures come from
/// the texture database (data/ttdb), and the models from the particle model dictionaries in the <c>drawables.rpf</c>
/// beside <c>fxlists.rpf</c> (<see cref="ReadModels"/>). What it holds is the rules: effects, emitters and particles with
/// their keyframed properties.
/// </summary>
public sealed class Gta6ParticleEffects
{
    public const uint ResourceKind = 72;

    // Rule sizes, checked over every dictionary of the game.
    const int KeyframePropertySize = 0x40, KeyframeSize = 0x20, EffectPropertyCount = 5, EmitterPropertyCount = 10, DomainPropertyCount = 6;
    const int TextureSlots = 13, ModelReferenceSize = 0x20, EvolutionSize = 0x18;

    public string Name { get; }
    public IReadOnlyList<Gta6ParticleEffectRule> EffectRules { get; }
    public IReadOnlyList<Gta6ParticleEmitterRule> EmitterRules { get; }
    public IReadOnlyList<Gta6ParticleRule> ParticleRules { get; }
    /// <summary>The joaat hashes of the models the particle rules draw (the dictionary's <c>.zdd</c> entries).</summary>
    public IReadOnlyList<uint> ModelHashes { get; }
    /// <summary>The joaat hashes of the models sampler domains spawn on (the dictionary's <c>drawablesamplers.rpf</c> <c>.zdr</c>).</summary>
    public IReadOnlyList<uint> SamplerModelHashes { get; }
    public IReadOnlyList<string> Issues { get; }

    /// <summary>Every texture the particle rules sample, by texture database hash, in first-use order.</summary>
    public IReadOnlyList<ulong> TextureHashes => [.. ParticleRules.SelectMany(rule => rule.Textures).Distinct()];

    internal Gta6ParticleEffects(string name, IReadOnlyList<Gta6ParticleEffectRule> effects, IReadOnlyList<Gta6ParticleEmitterRule> emitters,
        IReadOnlyList<Gta6ParticleRule> particles, IReadOnlyList<uint> models, IReadOnlyList<uint> samplers, IReadOnlyList<string> issues)
    {
        Name = name;
        EffectRules = effects;
        EmitterRules = emitters;
        ParticleRules = particles;
        ModelHashes = models;
        SamplerModelHashes = samplers;
        Issues = issues;
    }

    /// <summary>The path, in a game or pack archive, of the archive of particle models (<c>drawables.rpf</c>).</summary>
    public const string ModelArchivePath = "data/effects/ptfx/drawables";

    /// <summary>
    /// Reads the drawables the particle rules draw from particle model archives (<c>drawables.rpf</c>, beside
    /// <c>fxlists.rpf</c>). Its <c>.zdd</c> dictionaries are keyed by the joaat of the names the rules use, and are shared:
    /// a dictionary's own <c>.zdd</c> (same name) holds only its own models, most come from <c>core</c>, <c>ent_core</c>,
    /// <c>exp_core</c>, ... and a pack's dictionaries use the base game's. The archives are searched in order, the
    /// dictionary of the same name first, until every model is found. The drawables come in the order of their names.
    /// </summary>
    public IReadOnlyList<Gta6Drawable> ReadModels(IEnumerable<Rpf9Archive> archives, List<string> issues)
    {
        var missing = ModelHashes.ToHashSet();
        var found = new List<Gta6Drawable>();
        ulong own = Rpf9Names.Hash(Name);
        foreach (var archive in archives)
        {
            if (missing.Count == 0)
                break;
            foreach (var entry in archive.Entries.Where(entry => entry is { IsResource: true, Flags: Gta6DrawableFile.DictionaryKind })
                .OrderByDescending(entry => entry.NameHash == own))
            {
                if (missing.Count == 0)
                    break;
                try
                {
                    byte[] data = archive.Extract(entry);
                    ulong flags = entry.ResourceFlags!.Value;
                    if (!DictionaryHashes(data, flags).Any(missing.Contains))
                        continue;
                    var file = Gta6DrawableFile.Load(data, flags, entry.Flags);
                    issues.AddRange(file.Issues);
                    found.AddRange(file.Drawables.Where(drawable => missing.Remove(drawable.DictionaryHash)));
                }
                catch (Exception error) when (error is InvalidDataException or IOException or OverflowException)
                {
                    issues.Add($"{(entry.Path.Length > 0 ? entry.Path : $"Entry {entry.Index}")}: {error.Message}");
                }
            }
        }
        if (missing.Count > 0)
            issues.Add($"{missing.Count:N0} of the {ModelHashes.Count:N0} particle models were not found.");
        return [.. found.OrderBy(drawable => drawable.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The entries' name hashes of a drawable dictionary (pgDictionary +20), read without decoding its drawables.</summary>
    static uint[] DictionaryHashes(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        int count = Gta6Resource.U16(resource.Slice(0x28, 2));
        if (count == 0)
            return [];
        var hashes = resource.Slice(resource.Pointer(resource.Slice(0x20, 8)), count * 4L);
        var result = new uint[count];
        for (int i = 0; i < count; i++)
            result[i] = Gta6Resource.U32(hashes[(i * 4)..]);
        return result;
    }

    /// <param name="data">The resource's inflated data: its system section, then its graphics section.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    public static Gta6ParticleEffects Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var issues = new List<string>();
        // ptxFxList: +08 page map, +10 name, +20 the keyframe properties the behaviours register ({u64; u32 property id;
        // u32 behaviour hash}, filled in by the game), +28 effect rules, +30 emitter rules, +38 particle rules (each a
        // pgDictionary), +40 the particle models used and +58 the sampler models used (atMaps keyed by joaat).
        var root = resource.Slice(0, 0x70);
        string name = resource.ReadString(resource.Pointer(root[0x10..]));
        var effects = ReadDictionary(resource, resource.Pointer(root[0x28..]), ReadEffectRule, "effect", issues);
        var emitters = ReadDictionary(resource, resource.Pointer(root[0x30..]), ReadEmitterRule, "emitter", issues);
        var particles = ReadDictionary(resource, resource.Pointer(root[0x38..]), ReadParticleRule, "particle", issues);
        return new Gta6ParticleEffects(name, effects, emitters, particles, ReadHashSet(resource, 0x40), ReadHashSet(resource, 0x58), issues);
    }

    /// <summary>A pgDictionary of rules: +20 atArray of the names' joaat hashes, +30 atArray of the rules.</summary>
    static List<T> ReadDictionary<T>(Gta6Resource resource, long offset, Func<Gta6Resource, long, T> read, string kind, List<string> issues)
    {
        var rules = resource.PointerArray(offset + 0x30);
        if (Gta6Resource.U16(resource.Slice(offset + 0x28, 2)) != rules.Length)
            throw new InvalidDataException($"The {kind} rule dictionary's hash and rule counts differ.");
        var result = new List<T>(rules.Length);
        for (int i = 0; i < rules.Length; i++)
        {
            try
            {
                result.Add(read(resource, rules[i]));
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException or DecoderFallbackException)
            {
                issues.Add($"{kind} rule {i + 1}: {error.Message}");
            }
        }
        return result;
    }

    // ptxEffectRule (0x240): +18 f32 version (4.2), +20 name, +38 atArray of event emitters, +48 evolution list, +50 i32 how
    // often it repeats (-1 for ever), +78 and +7C f32 the least and most seconds it runs, +C0 five
    // keyframe properties, +230 joaat(name). Event emitter (0x88): +40 emitter rule name, +48 particle rule name, +50 and +58 the rules.
    static Gta6ParticleEffectRule ReadEffectRule(Gta6Resource resource, long offset)
    {
        string name = RequiredString(resource, offset + 0x20);
        var emitters = resource.PointerArray(offset + 0x38)
            .Select(emitter => new Gta6ParticleEventEmitter(OptionalString(resource, emitter + 0x40), OptionalString(resource, emitter + 0x48)))
            .ToList();
        // ptxEvolutionList: +00 atArray of {char* name; u32 joaat(name); u32; u64}, then the evolved properties.
        var evolutions = new List<string>();
        long list = resource.Pointer(resource.Slice(offset + 0x48, 8), optional: true);
        if (list >= 0)
        {
            var (items, count) = StructArray(resource, list);
            for (int i = 0; i < count; i++)
                evolutions.Add(RequiredString(resource, items + i * EvolutionSize));
        }
        return new Gta6ParticleEffectRule(name, emitters, evolutions, ReadProperties(resource, offset + 0xC0, EffectPropertyCount))
        {
            Loops = resource.U32(offset + 0x50) == uint.MaxValue,
            Duration = (resource.F32(offset + 0x78), resource.F32(offset + 0x7C)),
        };
    }

    // ptxEmitterRule (0x300): +18 f32 version (4.1), +1C joaat(name), +20 name, +30 creation, +38 target and +40 attractor
    // domain (optional), +48 ten keyframe properties, +2C8 atArray of pointers to them.
    static Gta6ParticleEmitterRule ReadEmitterRule(Gta6Resource resource, long offset)
    {
        string name = RequiredString(resource, offset + 0x20);
        var domains = new List<Gta6ParticleDomain>();
        foreach (int field in (int[])[0x30, 0x38, 0x40])
            if (resource.Pointer(resource.Slice(offset + field, 8), optional: true) is long domain and >= 0)
                domains.Add(ReadDomain(resource, domain));
        return new Gta6ParticleEmitterRule(name, domains, ReadProperties(resource, offset + 0x48, EmitterPropertyCount));
    }

    static readonly string[] DomainKinds = ["creation", "target", "attractor"];
    static readonly string[] DomainShapes = ["box", "sphere", "cylinder", "attractor", "model sampler"];

    // ptxDomain: +08 six keyframe properties, +188 u32 kind, +18C u32 shape, +190 four bools (world space, relative to the
    // point, to the creation domain, to the target domain, in GTA V's order; which way the targets of the game's emitters
    // lie bears out the second and the third, and one seen in the game), +194 f32 version (2.1), +198 atArray of pointers
    // to the properties; a sampler (shape 4) names its model at +1B0, with the joaat of the name at +1C0.
    static Gta6ParticleDomain ReadDomain(Gta6Resource resource, long offset)
    {
        var fields = resource.Slice(offset + 0x188, 12);
        uint kind = Gta6Resource.U32(fields), shape = Gta6Resource.U32(fields[4..]);
        string? model = shape == 4 ? OptionalString(resource, offset + 0x1B0) : null;
        return new Gta6ParticleDomain(kind < DomainKinds.Length ? DomainKinds[kind] : $"kind {kind}",
            shape < DomainShapes.Length ? DomainShapes[shape] : $"shape {shape}", string.IsNullOrEmpty(model) ? null : model,
            ReadProperties(resource, offset + 8, DomainPropertyCount)) { FromPoint = fields[9] != 0, FromCreation = fields[10] != 0 };
    }

    // ptxParticleRule (0x430): +70, +E0 and +150 the effects its three effect spawners play (empty when unused), +178 name,
    // +180 bit mask of the behaviour types it has, +188 atArray of the behaviours (ordered by type), +2F0 thirteen 64-bit
    // texture database hashes (zero when unused), +3B0 atArray of model references {char* name; u64; u32 joaat(name)}.
    static Gta6ParticleRule ReadParticleRule(Gta6Resource resource, long offset)
    {
        string name = RequiredString(resource, offset + 0x178);
        uint mask = Gta6Resource.U32(resource.Slice(offset + 0x180, 4));
        var items = resource.PointerArray(offset + 0x188);
        var types = Enumerable.Range(0, 32).Where(type => (mask >> type & 1) != 0).ToArray();
        if (types.Length != items.Length)
            throw new InvalidDataException($"{name}'s behaviour list does not match its behaviour mask.");
        var behaviours = new List<Gta6ParticleBehaviour>(items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            if (types[i] >= Behaviours.Length)
                throw new InvalidDataException($"{name} has the unknown behaviour type {types[i]}.");
            var (type, properties, modifier) = Behaviours[types[i]];
            behaviours.Add(new Gta6ParticleBehaviour(type, modifier ? OptionalString(resource, items[i] + 8) : null,
                [.. properties.Select(property => ReadProperty(resource, items[i] + property))]));
        }

        var textures = new List<ulong>();
        var slots = resource.Slice(offset + 0x2F0, TextureSlots * 8);
        for (int i = 0; i < TextureSlots; i++)
            if (BitConverter.ToUInt64(slots[(i * 8)..]) is ulong hash and not 0 && !textures.Contains(hash))
                textures.Add(hash);

        var models = new List<Gta6ParticleModel>();
        var (references, count) = StructArray(resource, offset + 0x3B0);
        for (int i = 0; i < count; i++)
        {
            long reference = references + i * ModelReferenceSize;
            // The name is written "<model>/<model>".
            string model = OptionalString(resource, reference);
            models.Add(new Gta6ParticleModel(model[(model.LastIndexOf('/') + 1)..], Gta6Resource.U32(resource.Slice(reference + 0x10, 4))));
        }

        var spawned = new List<string>();
        foreach (int field in (int[])[0x70, 0xE0, 0x150])
            if (OptionalString(resource, offset + field) is { Length: > 0 } effect)
                spawned.Add(effect);
        return new Gta6ParticleRule(name, behaviours, textures, models, spawned);
    }

    /// <summary>
    /// The behaviour types by the number the game registers them under (and the particle rule's mask uses): the name, the
    /// offsets of its keyframe properties, and whether it names a modifier at +08.
    /// </summary>
    static readonly (string Type, int[] Properties, bool Modifier)[] Behaviours =
    [
        ("ptxu_CameraEvolution", [0x08], false),
        ("ptxu_Age", [], false),
        ("ptxu_Acceleration", [0x08, 0x48], false),
        ("ptxu_Attractor", [0x08], false),
        ("ptxu_Velocity", [0x08], false),
        ("ptxu_Rotation", [0x08, 0x48, 0x88, 0xC8], false),
        ("ptxu_Noise", [0x08], false),
        ("ptxu_Size", [0x08, 0x48, 0x88, 0xC8], false),
        ("ptxu_Dampening", [0x08, 0x48], false),
        ("ptxu_MatrixWeight", [0x08], false),
        ("ptxu_River", [], false),
        ("ptxu_Wind", [0x08], false),
        ("ptxu_ZCull", [0x08, 0x48], false),
        ("ptxu_ModifierCull", [], true),
        ("ptxu_ModifierForce", [], true),
        ("ptxu_ModifierRestrict", [], true),
        ("ptxu_Collision", [0x28, 0x68], false),
        ("ptxu_AnimateTexture", [0x08], false),
        ("ptxu_UvDistortion", [0x08, 0x48], false),
        ("ptxu_Colour", PropertyRun(6), false),
        ("ptxu_ModifierTint", [], true),
        ("ptxu_Decal", [0x08], false),
        ("ptxu_Liquid", [], false),
        ("ptxu_Light", PropertyRun(9), false),
        ("ptxu_FogVolume", PropertyRun(7), false),
        ("ptxu_CloudVolume", PropertyRun(11), false),
        ("ptxu_GameObject", [], false),
        ("ptxd_Sprite", [], false),
        ("ptxd_Trail", [0x08], false),
        ("ptxd_Model", [], false),
    ];

    static int[] PropertyRun(int count) => [.. Enumerable.Range(0, count).Select(i => 0x08 + i * KeyframePropertySize)];

    static List<Gta6KeyframeProperty> ReadProperties(Gta6Resource resource, long offset, int count) =>
        [.. Enumerable.Range(0, count).Select(i => ReadProperty(resource, offset + i * KeyframePropertySize))];

    // ptxKeyframeProp (0x40): +08 atArray of keyframes, +28 joaat of the property's name. A keyframe (0x20): f32 time,
    // f32 1 / (time - previous time) (0 for the first), u64 0, then the value.
    static Gta6KeyframeProperty ReadProperty(Gta6Resource resource, long offset)
    {
        var (items, count) = StructArray(resource, offset + 8);
        var keyframes = new Gta6Keyframe[count];
        for (int i = 0; i < count; i++)
        {
            var keyframe = resource.Slice(items + i * KeyframeSize, KeyframeSize);
            keyframes[i] = new Gta6Keyframe(Gta6Resource.F32(keyframe),
                new Vector4(Gta6Resource.F32(keyframe[0x10..]), Gta6Resource.F32(keyframe[0x14..]), Gta6Resource.F32(keyframe[0x18..]),
                    Gta6Resource.F32(keyframe[0x1C..])));
        }
        return new Gta6KeyframeProperty(Gta6Resource.U32(resource.Slice(offset + 0x28, 4)), keyframes) { Offset = offset };
    }

    /// <summary>An atArray {T* items; u16 count; u16 capacity} of structures: where the items are, and how many.</summary>
    static (long Items, int Count) StructArray(Gta6Resource resource, long offset)
    {
        var array = resource.Slice(offset, 0x10);
        int count = Gta6Resource.U16(array[8..]);
        if (count > Gta6Resource.U16(array[10..]))
            throw new InvalidDataException("A GTA VI particle array's count exceeds its capacity.");
        return count == 0 ? (0, 0) : (resource.Pointer(array), count);
    }

    // atMap {Entry** buckets; u32 bucket count; u32; u32 used}; entry {u32 key; u64 value (filled in by the game); Entry* next}.
    static List<uint> ReadHashSet(Gta6Resource resource, long offset)
    {
        var map = resource.Slice(offset, 0x18);
        var keys = new List<uint>();
        long buckets = resource.Pointer(map, optional: true);
        uint bucketCount = Gta6Resource.U32(map[8..]), used = Gta6Resource.U32(map[0x10..]);
        if (buckets < 0)
            return keys;
        for (int i = 0; i < bucketCount; i++)
            for (long entry = resource.Pointer(resource.Slice(buckets + i * 8, 8), optional: true); entry >= 0;
                entry = resource.Pointer(resource.Slice(entry + 0x10, 8), optional: true))
            {
                keys.Add(Gta6Resource.U32(resource.Slice(entry, 4)));
                if (keys.Count > used)
                    throw new InvalidDataException("A GTA VI particle model map holds more entries than it counts.");
            }
        return keys;
    }

    static string RequiredString(Gta6Resource resource, long field) => resource.ReadString(resource.Pointer(resource.Slice(field, 8)));

    // Unused names point at an empty string (often the terminator of another name) rather than being null.
    static string OptionalString(Gta6Resource resource, long field) =>
        resource.Pointer(resource.Slice(field, 8), optional: true) is long at and >= 0 ? resource.ReadString(at) : "";

    static readonly Dictionary<uint, string> PropertyNames = BuildPropertyNames();

    /// <summary>The name of a keyframe property by its hash, or the hash as "0x" and 8 hex digits.</summary>
    public static string PropertyName(uint hash) => PropertyNames.GetValueOrDefault(hash) ?? $"0x{hash:X8}";

    // joaat("<class>:m_<name>KFP"), GTA V's names; those new in GTA VI were matched against candidate names.
    static Dictionary<uint, string> BuildPropertyNames()
    {
        var names = new Dictionary<uint, string>();
        void Add(string owner, string fields)
        {
            foreach (string field in fields.Split(' '))
            {
                string name = $"{owner}:m_{field}KFP";
                names[GtaHash.Joaat(name)] = name;
            }
        }
        Add("ptxEffectRule", "colourTintMin colourTintMax zoomScalar dataSphere dataCapsule");
        Add("ptxEmitterRule", "spawnRateOverTime spawnRateOverDist particleLife playbackRateScalar speedScalar sizeScalar accnScalar " +
            "dampeningScalar matrixWeightScalar inheritVelocity");
        foreach (string domain in (string[])["ptxCreationDomain", "ptxTargetDomain", "ptxAttractorDomain"])
            Add(domain, "position rotation sizeOuter sizeInner normalPosition normalVelocity");
        Add("ptxu_Acceleration", "xyzMin xyzMax");
        Add("ptxu_AnimateTexture", "animRate");
        Add("ptxu_Attractor", "strength");
        Add("ptxu_CloudVolume", "rgbTintMin rgbTintMax densityRange scaleMin scaleMax rotationMin rotationMax noisePhaseMin noisePhaseMax noiseAmplitude");
        Add("ptxu_Collision", "bounciness bounceDirVar");
        Add("ptxu_Colour", "rgbaMin rgbaMax emissiveIntensity");
        Add("ptxu_Dampening", "xyzMin xyzMax");
        Add("ptxu_Decal", "dimensions alpha");
        Add("ptxu_FogVolume", "rgbTintMin rgbTintMax densityRange scaleMin scaleMax rotationMin rotationMax");
        Add("ptxu_Light", "rgbMin rgbMax intensity range coronaRgbMin coronaRgbMax coronaIntensity coronaSize coronaFlare");
        Add("ptxu_MatrixWeight", "mtxWeight");
        Add("ptxu_Noise", "posNoiseMin posNoiseMax velNoiseMin velNoiseMax");
        Add("ptxu_Rotation", "initialAngleMin initialAngleMax angleMin angleMax");
        Add("ptxu_Size", "whdMin whdMax tblrScalar tblrVelScalar");
        Add("ptxu_UvDistortion", "strengthA strengthB");
        Add("ptxu_Velocity", "angle");
        Add("ptxu_Wind", "influence");
        Add("ptxu_ZCull", "height fadeDist");
        Add("ptxd_Trail", "texInfo");
        return names;
    }

    /// <summary>The name a texture of the texture database is shown under: its hash as "0x" and 16 hex digits.</summary>
    public static string TextureName(ulong hash) => $"0x{hash:X16}";

    /// <summary>
    /// The dictionary as text: its rules, with each one's emitters, domains, behaviours, textures and models, and the
    /// keyframes of every property that has any (the others keep the game's defaults).
    /// </summary>
    public string Describe(bool keyframes = true)
    {
        var text = new StringBuilder();
        text.AppendLine(Name);
        text.AppendLine($"{EffectRules.Count:N0} effect rules, {EmitterRules.Count:N0} emitter rules, {ParticleRules.Count:N0} particle rules");
        text.AppendLine($"{ModelHashes.Count:N0} particle models, {SamplerModelHashes.Count:N0} sampler models, {TextureHashes.Count:N0} textures");
        foreach (string issue in Issues)
            text.AppendLine(issue);

        text.AppendLine().AppendLine("Effect rules");
        foreach (var effect in EffectRules)
        {
            text.AppendLine($"  {effect.Name}");
            if (effect.Evolutions.Count > 0)
                text.AppendLine($"    Evolutions: {string.Join(", ", effect.Evolutions)}");
            foreach (var emitter in effect.Emitters)
                text.AppendLine($"    Emitter: {emitter.EmitterRule}, particle: {emitter.ParticleRule}");
            AppendProperties(text, effect.Properties, "    ", keyframes);
        }

        text.AppendLine().AppendLine("Emitter rules");
        foreach (var emitter in EmitterRules)
        {
            text.AppendLine($"  {emitter.Name}");
            foreach (var domain in emitter.Domains)
            {
                text.AppendLine($"    {char.ToUpperInvariant(domain.Kind[0])}{domain.Kind[1..]} domain: {domain.Shape}" +
                    (domain.SamplerModel != null ? $" ({domain.SamplerModel})" : ""));
                AppendProperties(text, domain.Properties, "      ", keyframes);
            }
            AppendProperties(text, emitter.Properties, "    ", keyframes);
        }

        text.AppendLine().AppendLine("Particle rules");
        foreach (var particle in ParticleRules)
        {
            text.AppendLine($"  {particle.Name}");
            foreach (var behaviour in particle.Behaviours)
            {
                text.AppendLine($"    {behaviour.Type}" + (string.IsNullOrEmpty(behaviour.Modifier) ? "" : $" ({behaviour.Modifier})"));
                AppendProperties(text, behaviour.Properties, "      ", keyframes);
            }
            if (particle.Textures.Count > 0)
                text.AppendLine($"    Textures: {string.Join(", ", particle.Textures.Select(TextureName))}");
            if (particle.Models.Count > 0)
                text.AppendLine($"    Models: {string.Join(", ", particle.Models.Select(model => model.Name))}");
            if (particle.SpawnedEffects.Count > 0)
                text.AppendLine($"    Spawns: {string.Join(", ", particle.SpawnedEffects)}");
        }
        return text.ToString();
    }

    static void AppendProperties(StringBuilder text, IReadOnlyList<Gta6KeyframeProperty> properties, string indent, bool keyframes)
    {
        if (!keyframes)
            return;
        foreach (var property in properties.Where(property => property.Keyframes.Count > 0))
            text.AppendLine($"{indent}{property.Name}: {string.Join("; ", property.Keyframes.Select(Format))}");

        static string Format(Gta6Keyframe keyframe) => string.Create(CultureInfo.InvariantCulture,
            $"{keyframe.Time:0.###} = {keyframe.Value.X:0.###}, {keyframe.Value.Y:0.###}, {keyframe.Value.Z:0.###}, {keyframe.Value.W:0.###}");
    }
}
