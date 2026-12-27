using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;
using OpenSix.Core.Formats.Gta6.Packages;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>New keyframes for one property of a rule: each is a time (0 to 1) and up to four values.</summary>
public sealed record Gta6ParticleKeyEdit(string Rule, string Property, IReadOnlyList<float[]> Keys);

/// <summary>What is changed on a whole effect or on one layer of it.</summary>
public record Gta6ParticleAdjustment
{
    /// <summary>The colour its brightest particles get (0 to 1); darker ones keep their brightness beside them.</summary>
    public Vector3? Colour { get; init; }
    /// <summary>How many times larger the particles are.</summary>
    public float Size { get; init; } = 1;
    /// <summary>How many times faster they start.</summary>
    public float Speed { get; init; } = 1;
    /// <summary>How many times more of them there are.</summary>
    public float Amount { get; init; } = 1;
    /// <summary>How many times longer they last.</summary>
    public float Life { get; init; } = 1;
    /// <summary>What pulls them up more than before (down when negative), in metres per second squared.</summary>
    public float Rise { get; init; }
    /// <summary>How far the way they go is tilted forward, in degrees: 90 turns up into forward.</summary>
    public float Tilt { get; init; }
    /// <summary>How far the way they go is turned to the right about the vertical, in degrees.</summary>
    public float Turn { get; init; }
    /// <summary>It spawns no particles.</summary>
    public bool Off { get; init; }
}

/// <summary>What an addon effect does differently from the game's effect it is a copy of.</summary>
public sealed record Gta6ParticleChanges : Gta6ParticleAdjustment
{
    /// <summary>Changes to single layers (<see cref="Gta6ParticleAddon.Layers"/>) by name, on top of the whole effect's.</summary>
    public IReadOnlyDictionary<string, Gta6ParticleAdjustment> Layers { get; init; } = new Dictionary<string, Gta6ParticleAdjustment>();
    /// <summary>Single properties, set after the changes above.</summary>
    public IReadOnlyList<Gta6ParticleKeyEdit> Keys { get; init; } = [];
}

/// <summary>A part of an effect that can be changed by itself: the emitters that share a rule, mostly one.</summary>
public sealed record Gta6ParticleLayer(string Name, IReadOnlyList<Gta6ParticleEventEmitter> Emitters);

/// <summary>An effect with its changes made, for a preview: each emitter with its rules and its layer.</summary>
/// <param name="NoEffect">What was asked for but does nothing on this effect, in words.</param>
public sealed record Gta6ParticleEffectParts(Gta6ParticleEffectRule Effect, IReadOnlyList<Gta6ParticleEmitterParts> Emitters, IReadOnlyList<string> NoEffect);

public sealed record Gta6ParticleEmitterParts(string Layer, Gta6ParticleEmitterRule Emitter, Gta6ParticleRule Particle);

/// <summary>A built particle dictionary: its resource and the effects it plays by name.</summary>
public sealed record Gta6BuiltParticles(string Dictionary, byte[] Data, ulong Flags, IReadOnlyList<string> Effects, IReadOnlyList<string> Log);

/// <summary>
/// Makes addon particle effects from the game's: a copy of a particle dictionary (<c>.zpt</c>) under a new name that plays
/// one effect of it, with changes. Everything the copy keeps stays where it was; new names and keyframes are put after the
/// system section, whose end nothing in the file depends on.
/// </summary>
public static class Gta6ParticleAddon
{
    const float LeastFactor = 0.01f, MostFactor = 100, MostRise = 100, MostAngle = 360;

    /// <param name="data">The game's dictionary (inflated), with its page flags.</param>
    /// <param name="effect">The effect to copy.</param>
    /// <param name="dictionary">The new dictionary's name, which the game loads it by.</param>
    /// <param name="name">The copied effect's new name.</param>
    public static Gta6BuiltParticles Build(byte[] data, ulong flags, string effect, string dictionary, string name, Gta6ParticleChanges changes)
    {
        ValidateName(dictionary, "dictionary");
        ValidateName(name, "effect");
        Validate(changes);

        var source = Gta6ParticleEffects.Load(data, flags);
        if (source.Issues.Count > 0)
            throw new InvalidDataException($"{source.Name} can't be copied: {source.Issues[0]}");
        var log = new List<string>();
        var kept = Closure(source, effect, log);
        if (kept.Skip(1).FirstOrDefault(other => Same(other.Name, name)) is { } taken)
            throw new ArgumentException($"{source.Name} already has an effect {taken.Name} that {effect} spawns: choose another name.");

        var writer = new Writer(data, flags);
        writer.Rename(dictionary);
        writer.KeepEffects([.. kept.Select(rule => rule.Name)], kept[0].Name, name);
        var rules = RulesOf(source, kept);
        foreach (var (property, keyframes) in Change(rules, Layers(kept[0]), changes, log, log))
            writer.SetKeyframes(property, keyframes);

        var (built, builtFlags) = writer.Build();
        var check = Gta6ParticleEffects.Load(built, builtFlags);
        var effects = check.EffectRules.Select(rule => rule.Name).ToList();
        if (check.Issues.Count > 0 || check.Name != dictionary || !effects.Contains(name) || effects.Count != kept.Count)
            throw new InvalidDataException($"The copy of {source.Name} doesn't read back: {check.Issues.FirstOrDefault() ?? "its names are wrong"}.");
        if (rules.Any(rule => rule.HasModels))
            log.Add("The effect draws or spawns on models. The game may look for them under the new dictionary's name, so check them in the game.");
        return new Gta6BuiltParticles(dictionary, built, builtFlags, effects, log);
    }

    /// <summary>Whether every number can be used; says which can't.</summary>
    public static void Validate(Gta6ParticleChanges changes)
    {
        foreach (var made in changes.Layers.Values.Prepend(changes))
        {
            foreach (var (factor, what) in new[] { (made.Size, "size"), (made.Speed, "speed"), (made.Amount, "amount"), (made.Life, "life") })
                if (!(factor is >= LeastFactor and <= MostFactor))
                    throw new ArgumentException($"The {what} must be from {LeastFactor} to {MostFactor} times the original's.");
            if (!(made.Rise is >= -MostRise and <= MostRise))
                throw new ArgumentException($"The rise must be from -{MostRise} to {MostRise} metres per second squared.");
            foreach (var (angle, what) in new[] { (made.Tilt, "tilt"), (made.Turn, "turn") })
                if (!(angle is >= -MostAngle and <= MostAngle))
                    throw new ArgumentException($"The {what} must be from -{MostAngle} to {MostAngle} degrees.");
        }
    }

    /// <summary>The effect's layers. Emitters that play the same emitter or particle rule can't differ, so they are one layer.</summary>
    public static IReadOnlyList<Gta6ParticleLayer> Layers(Gta6ParticleEffectRule effect)
    {
        var groups = new List<List<Gta6ParticleEventEmitter>>();
        foreach (var emitter in effect.Emitters)
        {
            var joined = groups.Where(group => group.Any(other => Same(other.EmitterRule, emitter.EmitterRule) || Same(other.ParticleRule, emitter.ParticleRule))).ToList();
            var into = joined.FirstOrDefault();
            if (into == null)
                groups.Add(into = []);
            foreach (var other in joined.Skip(1))
            {
                into.AddRange(other);
                groups.Remove(other);
            }
            into.Add(emitter);
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. groups.Select(group =>
        {
            // Two layers' first particles have different rules, so their names differ; an empty one is numbered.
            string name = group[0].ParticleRule.Length > 0 ? group[0].ParticleRule : group[0].EmitterRule;
            return new Gta6ParticleLayer(names.Add(name) ? name : $"{name}_{names.Count}", group);
        })];
    }

    /// <summary>The effect as the changes make it, without building a file. Effects its particles spawn are not in it.</summary>
    public static Gta6ParticleEffectParts Parts(Gta6ParticleEffects source, string effect, Gta6ParticleChanges changes)
    {
        Validate(changes);
        var kept = Closure(source, effect, []);
        var noEffect = new List<string>();
        var layers = Layers(kept[0]);
        var changed = new Dictionary<Gta6KeyframeProperty, IReadOnlyList<Gta6Keyframe>>(
            Change(RulesOf(source, kept), layers, changes, [], noEffect).Select(change => KeyValuePair.Create(change.Property, change.Keyframes)), ReferenceEqualityComparer.Instance);
        IReadOnlyList<Gta6KeyframeProperty> Made(IReadOnlyList<Gta6KeyframeProperty> properties) =>
            [.. properties.Select(property => changed.TryGetValue(property, out var keyframes) ? property with { Keyframes = keyframes } : property)];
        var parts = new List<Gta6ParticleEmitterParts>();
        foreach (var layer in layers)
            foreach (var played in layer.Emitters)
                if (source.EmitterRules.FirstOrDefault(rule => Same(rule.Name, played.EmitterRule)) is { } emitter &&
                    source.ParticleRules.FirstOrDefault(rule => Same(rule.Name, played.ParticleRule)) is { } particle)
                    parts.Add(new Gta6ParticleEmitterParts(layer.Name,
                        emitter with { Properties = Made(emitter.Properties), Domains = [.. emitter.Domains.Select(domain => domain with { Properties = Made(domain.Properties) })] },
                        particle with { Behaviours = [.. particle.Behaviours.Select(behaviour => behaviour with { Properties = Made(behaviour.Properties) })] }));
        return new Gta6ParticleEffectParts(kept[0] with { Properties = Made(kept[0].Properties) }, parts, noEffect);
    }

    /// <summary>A dictionary built before (<c>particle-make --out</c>), read back to install it.</summary>
    public static Gta6BuiltParticles Read(byte[] data, ulong flags)
    {
        if (data.LongLength != (long)(flags & 0xFFFFFFF0) + (long)(flags >> 32 & 0xFFFFFFF0))
            throw new InvalidDataException("The particle dictionary's size doesn't match its page flags.");
        var effects = Gta6ParticleEffects.Load(data, flags);
        ValidateName(effects.Name, "dictionary");
        return new Gta6BuiltParticles(effects.Name, data, flags, [.. effects.EffectRules.Select(rule => rule.Name)], []);
    }

    /// <summary>
    /// Writes a built dictionary as a mod package (<c>.o6mod</c>). A package that is there already keeps its id, so the new
    /// one replaces it where it is installed.
    /// </summary>
    public static void WritePackage(string path, Gta6BuiltParticles built, string label, string author)
    {
        string id = Guid.NewGuid().ToString("D"), version = "1.0";
        if (File.Exists(path))
        {
            using var old = Gta6ModPackage.Open(path);
            if (old.Manifest.Items is not [Gta6PackageParticlesItem item] || item.Dictionary != built.Dictionary)
                throw new InvalidOperationException($"{path} is another mod package: choose another file.");
            (id, version) = (old.Manifest.Id, old.Manifest.Version);
        }
        string file = $"{Gta6ModPackage.ContentFolder}{built.Dictionary}.zpt", temporary = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temporary, built.Data);
            Gta6ModPackageWriter.Write(path, new Gta6ModPackageManifest
            {
                Id = id, Name = label, Version = version, Author = author,
                Items = [new Gta6PackageParticlesItem(built.Dictionary, file, built.Flags, label)],
            }, new Dictionary<string, string> { [file] = temporary });
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Whether a dictionary or effect can have this name.</summary>
    public static bool IsName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    /// <summary>A name the game can look up: lower-case letters, digits and '_'.</summary>
    public static void ValidateName(string name, string what)
    {
        if (!IsName(name))
            throw new ArgumentException($"'{name}' can't be the {what}'s name: use up to 64 lower-case letters, digits and '_'.");
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // The effect, and those its particles spawn, and so on.
    static List<Gta6ParticleEffectRule> Closure(Gta6ParticleEffects source, string effect, List<string> log)
    {
        var first = source.EffectRules.FirstOrDefault(rule => Same(rule.Name, effect))
            ?? throw new ArgumentException($"{source.Name} has no effect {effect} (it has {string.Join(", ", source.EffectRules.Take(20).Select(rule => rule.Name))}).");
        var kept = new List<Gta6ParticleEffectRule> { first };
        for (int i = 0; i < kept.Count; i++)
            foreach (string spawned in ParticlesOf(source, kept[i]).SelectMany(rule => rule.SpawnedEffects))
            {
                if (Same(spawned, first.Name))
                    throw new NotSupportedException($"{first.Name} spawns itself, which can't be renamed.");
                if (kept.Any(rule => Same(rule.Name, spawned)))
                    continue;
                if (source.EffectRules.FirstOrDefault(rule => Same(rule.Name, spawned)) is { } rule)
                    kept.Add(rule);
                else
                    log.Add($"{kept[i].Name} spawns {spawned}, which {source.Name} doesn't have.");
            }
        return kept;
    }

    static IEnumerable<Gta6ParticleRule> ParticlesOf(Gta6ParticleEffects source, Gta6ParticleEffectRule effect) =>
        source.ParticleRules.Where(rule => effect.Emitters.Any(emitter => Same(emitter.ParticleRule, rule.Name)));

    enum RuleKind { Effect, Emitter, Particle }

    sealed record Rule(RuleKind Kind, string Name, IReadOnlyList<Gta6KeyframeProperty> Properties, IReadOnlyList<Gta6KeyframeProperty> Colours, bool HasModels = false)
    {
        /// <summary>The regions of an emitter.</summary>
        public IReadOnlyList<Gta6ParticleDomain> Domains { get; init; } = [];

        public Gta6KeyframeProperty? Find(string name) => Properties.FirstOrDefault(property => property.Name == name);
    }

    // Every rule the effects play; the rules of the source they leave out stay as they are, unused.
    static List<Rule> RulesOf(Gta6ParticleEffects source, List<Gta6ParticleEffectRule> effects)
    {
        var rules = new List<Rule>();
        foreach (var effect in effects)
            rules.Add(new Rule(RuleKind.Effect, effect.Name, effect.Properties, []));
        var played = effects.SelectMany(effect => effect.Emitters).ToList();
        foreach (var emitter in source.EmitterRules.Where(rule => played.Any(emitter => Same(emitter.EmitterRule, rule.Name))))
            rules.Add(new Rule(RuleKind.Emitter, emitter.Name, [.. emitter.Properties, .. emitter.Domains.SelectMany(domain => domain.Properties)], [],
                emitter.Domains.Any(domain => domain.SamplerModel != null)) { Domains = emitter.Domains });
        foreach (var particle in effects.SelectMany(effect => ParticlesOf(source, effect)).Distinct())
            rules.Add(new Rule(RuleKind.Particle, particle.Name, [.. particle.Behaviours.SelectMany(behaviour => behaviour.Properties)],
                // How strongly it glows comes first, then the least and the most colour a particle can have over its life.
                [.. particle.Behaviours.Where(behaviour => behaviour.Type == "ptxu_Colour").SelectMany(behaviour => behaviour.Properties.Skip(1).Take(2))],
                particle.Models.Count > 0));
        return rules;
    }

    static List<(Gta6KeyframeProperty Property, IReadOnlyList<Gta6Keyframe> Keyframes)> Change(List<Rule> rules, IReadOnlyList<Gta6ParticleLayer> layers,
        Gta6ParticleChanges changes, List<string> log, List<string> noEffect)
    {
        var changed = new Dictionary<Gta6KeyframeProperty, IReadOnlyList<Gta6Keyframe>>(ReferenceEqualityComparer.Instance);
        Adjust(rules, changes, "", changed, log, noEffect);
        foreach (var (name, adjustment) in changes.Layers)
        {
            var layer = layers.FirstOrDefault(layer => Same(layer.Name, name))
                ?? throw new ArgumentException($"The effect has no layer {name} (it has {string.Join(", ", layers.Select(layer => layer.Name))}).");
            Adjust([.. rules.Where(rule => rule.Kind switch
            {
                RuleKind.Emitter => layer.Emitters.Any(emitter => Same(emitter.EmitterRule, rule.Name)),
                RuleKind.Particle => layer.Emitters.Any(emitter => Same(emitter.ParticleRule, rule.Name)),
                _ => false,
            })], adjustment, layer.Name + ": ", changed, log, noEffect);
        }

        foreach (var edit in changes.Keys)
        {
            var found = rules.Where(rule => Same(rule.Name, edit.Rule)).SelectMany(rule => rule.Properties)
                .Where(property => Same(property.Name, edit.Property)).ToList();
            if (found.Count != 1)
                throw new ArgumentException(found.Count == 0 ? $"The effect has no property {edit.Property} in a rule {edit.Rule}." : $"{edit.Rule} has {edit.Property} more than once.");
            changed[found[0]] = Keyframes(edit);
        }
        return [.. changed.Select(change => (change.Key, change.Value))];
    }

    // Makes one adjustment on some of the rules, on top of what is changed already.
    static void Adjust(List<Rule> rules, Gta6ParticleAdjustment made, string scope, Dictionary<Gta6KeyframeProperty, IReadOnlyList<Gta6Keyframe>> changed,
        List<string> log, List<string> noEffect)
    {
        IReadOnlyList<Gta6Keyframe> Now(Gta6KeyframeProperty property) => changed.GetValueOrDefault(property) ?? property.Keyframes;
        List<Gta6KeyframeProperty> Keyed(params string[] names) =>
            [.. rules.SelectMany(rule => rule.Properties).Where(property => names.Contains(property.Name) && Now(property).Count > 0)];
        void Set(List<Gta6KeyframeProperty> properties, Func<Vector4, Vector4> change)
        {
            foreach (var property in properties)
                changed[property] = [.. Now(property).Select(key => key with { Value = change(key.Value) })];
        }
        void Tell(int count, string done, string nothing) => (count > 0 ? log : noEffect).Add(scope + (count > 0 ? done : nothing));
        void Multiply(float factor, string what, params string[] names)
        {
            if (factor == 1)
                return;
            var properties = Keyed(names);
            Set(properties, value => value * factor);
            Tell(properties.Count, $"{what}: {properties.Count} properties times {factor:0.###}.", $"{what}: nothing to change, it uses the game's own values.");
        }
        Multiply(made.Size, "Size", "ptxu_Size:m_whdMinKFP", "ptxu_Size:m_whdMaxKFP", "ptxu_Decal:m_dimensionsKFP");
        Multiply(made.Speed, "Speed", "ptxEmitterRule:m_speedScalarKFP");
        Multiply(made.Amount, "Amount", SpawnRates);
        Multiply(made.Life, "Life", "ptxEmitterRule:m_particleLifeKFP");

        if (made.Rise != 0)
        {
            var pulls = Keyed("ptxu_Acceleration:m_xyzMinKFP", "ptxu_Acceleration:m_xyzMaxKFP");
            Set(pulls, value => value with { Z = value.Z + made.Rise });
            Tell(pulls.Count, $"Rise: {pulls.Count} properties {made.Rise:+0.###;-0.###}.", "Rise: nothing pulls these particles, so there is nothing to change.");
        }
        if (made.Tilt != 0 || made.Turn != 0)
        {
            const float Degree = MathF.PI / 180;
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -made.Turn * Degree) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -made.Tilt * Degree);
            int turned = rules.Count(rule => TurnWay(rule, turn, Now, changed));
            Tell(turned, $"Direction: {turned} emitters.", "Direction: these particles go all round, so there is nothing to turn.");
        }
        if (made.Colour is { } colour)
        {
            var colours = rules.SelectMany(rule => rule.Colours).Where(property => Now(property).Count > 0).ToList();
            // Colours above 1 glow: they keep how far they are above it.
            float brightest = Math.Min(1, colours.SelectMany(Now).Select(Brightness).DefaultIfEmpty(0).Max());
            if (brightest > 0)
                Set(colours, value => new Vector4(colour * (Brightness(value) / brightest), value.W));
            Tell(brightest > 0 ? colours.Count : 0, $"Colour: {colours.Count} properties.", "Colour: the particles have none of their own to change.");
        }
        if (made.Off)
        {
            foreach (var property in rules.SelectMany(rule => rule.Properties).Where(property => SpawnRates.Contains(property.Name)))
                changed[property] = [new Gta6Keyframe(0, Vector4.Zero)];
            log.Add(scope + "Off.");
        }
    }

    // Turns the way an emitter's particles go: from the middle of where they are made towards the target. The target is moved
    // in the space it is counted in, which can be turned with the creation region. False when they go all round.
    static bool TurnWay(Rule rule, Quaternion turn, Func<Gta6KeyframeProperty, IReadOnlyList<Gta6Keyframe>> now,
        Dictionary<Gta6KeyframeProperty, IReadOnlyList<Gta6Keyframe>> changed)
    {
        const float LeastDistance = 0.02f;
        if (rule.Domains.FirstOrDefault(domain => domain.Kind == "target") is not { } domain || rule.Find("ptxTargetDomain:m_positionKFP") is not { } target)
            return false;
        IReadOnlyList<Gta6Keyframe> Creation(string name, bool matters) => matters && rule.Find("ptxCreationDomain:m_" + name) is { } property ? now(property) : [];
        var turns = Creation("rotationKFP", domain.FromCreation);
        var middles = Creation("positionKFP", !domain.FromCreation && !domain.FromPoint);
        var places = now(target);

        bool directed = false;
        var keys = new List<Gta6Keyframe>();
        foreach (float time in places.Concat(turns).Concat(middles).Select(key => key.Time).Distinct().Order())
        {
            var place = Gta6ParticlePreview.At(places, time, Vector4.Zero);
            var middle = Position(Gta6ParticlePreview.At(middles, time, Vector4.Zero));
            var region = Gta6ParticlePreview.TurnOf(Gta6ParticlePreview.At(turns, time, Vector4.Zero));
            var way = Position(place) - middle;
            directed |= way.Length() > LeastDistance;
            keys.Add(new Gta6Keyframe(time, new Vector4(middle + Vector3.Transform(way, Quaternion.Conjugate(region) * turn * region), place.W)));
        }
        if (directed)
            changed[target] = keys;
        return directed;
    }

    static readonly string[] SpawnRates = ["ptxEmitterRule:m_spawnRateOverTimeKFP", "ptxEmitterRule:m_spawnRateOverDistKFP"];

    static Vector3 Position(Vector4 value) => new(value.X, value.Y, value.Z);

    static float Brightness(Gta6Keyframe key) => Brightness(key.Value);

    static float Brightness(Vector4 value) => Math.Max(value.X, Math.Max(value.Y, value.Z));

    static Gta6Keyframe[] Keyframes(Gta6ParticleKeyEdit edit)
    {
        string where = $"{edit.Rule}, {edit.Property}";
        if (edit.Keys.Count == 0)
            throw new ArgumentException($"{where}: give at least one key.");
        var keyframes = new Gta6Keyframe[edit.Keys.Count];
        for (int i = 0; i < keyframes.Length; i++)
        {
            var key = edit.Keys[i];
            if (key.Length is < 2 or > 5 || !key.All(float.IsFinite))
                throw new ArgumentException($"{where}: a key is a time and one to four values.");
            if (key[0] is < 0 or > 1 || (i > 0 && key[0] <= keyframes[i - 1].Time))
                throw new ArgumentException($"{where}: the times go up from 0 to 1.");
            float Value(int at) => at < key.Length ? key[at] : 0;
            keyframes[i] = new Gta6Keyframe(key[0], new Vector4(Value(1), Value(2), Value(3), Value(4)));
        }
        return keyframes;
    }

    // Changes a dictionary's resource. The layout is described in Gta6ParticleEffects.
    sealed class Writer
    {
        const uint SystemBase = 0x5000_0000;
        const int KeyframeSize = 0x20, MemoryChunk = 0x10000;

        readonly Gta6Resource resource;
        readonly byte[] data;
        readonly List<byte> added = [];

        public Writer(byte[] source, ulong flags)
        {
            data = [.. source];
            resource = new Gta6Resource(data, flags);
        }

        public void Rename(string dictionary) => Point(0x10, Text(dictionary));

        /// <summary>Leaves only the named effects in the dictionary, one of them under a new name.</summary>
        public void KeepEffects(IReadOnlyList<string> names, string renamed, string name)
        {
            long dictionary = resource.PointerAt(0x28);
            var kept = new List<(uint Hash, long Offset)>();
            foreach (var (hash, offset) in resource.Dictionary(dictionary))
            {
                string effect = resource.ReadString(resource.PointerAt(offset + 0x20));
                if (!names.Contains(effect))
                    continue;
                if (effect != renamed)
                {
                    kept.Add((hash, offset));
                    continue;
                }
                uint joaat = GtaHash.Joaat(name);
                Point(offset + 0x20, Text(name));
                U32(offset + 0x230, joaat);
                kept.Add((joaat, offset));
            }
            // The game looks a name's hash up by halving the list, so it is kept in order.
            kept.Sort((a, b) => a.Hash.CompareTo(b.Hash));
            long hashes = resource.PointerAt(dictionary + 0x20), rules = resource.PointerAt(dictionary + 0x30);
            for (int i = 0; i < kept.Count; i++)
            {
                U32(hashes + i * 4, kept[i].Hash);
                Point(rules + i * 8, kept[i].Offset);
            }
            Count(dictionary + 0x28, kept.Count);
            Count(dictionary + 0x38, kept.Count);
        }

        public void SetKeyframes(Gta6KeyframeProperty property, IReadOnlyList<Gta6Keyframe> keyframes)
        {
            var bytes = new byte[keyframes.Count * KeyframeSize];
            for (int i = 0; i < keyframes.Count; i++)
            {
                var at = bytes.AsSpan(i * KeyframeSize);
                var (time, value) = keyframes[i];
                BinaryPrimitives.WriteSingleLittleEndian(at, time);
                BinaryPrimitives.WriteSingleLittleEndian(at[4..], i > 0 ? 1 / (time - keyframes[i - 1].Time) : 0);
                for (int axis = 0; axis < 4; axis++)
                    BinaryPrimitives.WriteSingleLittleEndian(at[(0x10 + axis * 4)..], value[axis]);
            }
            Point(property.Offset + 8, Add(bytes));
            Count(property.Offset + 0x10, keyframes.Count);
        }

        public (byte[] Data, ulong Flags) Build()
        {
            // The game loads a section as its largest multiple of 64 KB and then the rest, and nothing may lie across the two:
            // a section over 64 KB is made a whole multiple, which is one chunk.
            long system = resource.SystemSize + added.Count;
            int alignment = system > MemoryChunk ? MemoryChunk : 16;
            system = (system + alignment - 1) / alignment * alignment;
            data[resource.PointerAt(8) + 8] = (byte)Rpf9Archive.ResourceChunks((int)system).Count;

            int start = (int)resource.SystemSize;
            var built = new byte[system + data.Length - start];
            data.AsSpan(0, start).CopyTo(built);
            added.CopyTo(built, start);
            data.AsSpan(start).CopyTo(built.AsSpan((int)system));
            return (built, (resource.Flags & ~0xFFFFFFF0UL) | (ulong)system);
        }

        long Text(string text) => Add([.. Encoding.ASCII.GetBytes(text), 0]);

        // Where the bytes will be: after the section, each on 16 bytes.
        long Add(byte[] bytes)
        {
            long at = resource.SystemSize + added.Count;
            added.AddRange(bytes);
            added.AddRange(new byte[-bytes.Length & 15]);
            return at;
        }

        void Point(long at, long target) => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan((int)at), SystemBase + (ulong)target);

        void U32(long at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at), value);

        // An array's count and capacity.
        void Count(long at, int count)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)at), checked((ushort)count));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)at + 2), checked((ushort)count));
        }
    }
}
