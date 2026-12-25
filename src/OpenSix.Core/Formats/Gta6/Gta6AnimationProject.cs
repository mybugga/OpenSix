using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// An animation made in the Scene Builder: one or more peds with keys for their <c>SKEL_</c> bones, kept relative to the
/// rest pose so that they play on Jason and on Lucia, the objects they do something with, effects, and cameras. It is saved as JSON
/// (<c>.o6anim</c>); <see cref="Gta6Scene"/> poses it and makes its clips, one for each ped.
/// </summary>
public sealed class Gta6AnimationProject
{
    public const string Extension = ".o6anim";
    public const int MostFrames = 18000, MostPeds = 4, MostObjects = 16, MostEffects = 16, MostCameras = 8;

    /// <summary>What an animation has as long as nobody chooses its length and frame rate.</summary>
    public const int UsualLastFrame = 60, UsualFramesPerSecond = 30;

    /// <summary>The words there are beside the cameras' names: for the game's own camera, which follows the player, for no cut, and for each camera in turn as the cuts have them.</summary>
    public const string PlayersCamera = "player", NoCut = "none", AllCuts = "cuts";

    // Projects of one ped alone were saved as version 1; what they hold is a ped of version 2.
    const int FirstVersion = 1, Version = 2;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly List<Gta6ScenePed> peds = [new() { Name = PedPrefix + "1" }];
    readonly List<Gta6SceneObject> objects = [];
    readonly List<Gta6SceneEffect> effects = [];
    readonly List<Gta6SceneCamera> cameras = [];
    readonly SortedList<int, string?> cuts = [];
    const string PedPrefix = "ped";
    int lastFrame = UsualLastFrame;
    float framesPerSecond = UsualFramesPerSecond;

    public string Name { get; set; } = "my_animation";

    /// <summary>Who made it: shown to those who install it from a package.</summary>
    public string? Author { get; set; }

    public bool FootSteps { get; set; } = true;

    /// <summary>How the game plays it.</summary>
    public Gta6PlaySettings Play { get; set; } = Gta6PlaySettings.Default;

    /// <summary>The peds: one at least.</summary>
    public IReadOnlyList<Gta6ScenePed> Peds => peds;
    public IReadOnlyList<Gta6SceneObject> Objects => objects;
    public IReadOnlyList<Gta6SceneEffect> Effects => effects;

    public IReadOnlyList<Gta6SceneCamera> Cameras => cameras;

    /// <summary>What the scene is seen through from a frame on: a camera of it by its name, or null for the player's own, which is on before the first cut.</summary>
    public IReadOnlyDictionary<int, string?> Cuts => cuts;

    /// <summary>Peds, objects, effects and cameras.</summary>
    public IEnumerable<Gta6ScenePart> Parts => [.. peds, .. objects, .. effects, .. cameras];

    /// <summary>The effects made for the scene, each once however often it plays: the game has none of them before.</summary>
    public IEnumerable<Gta6ParticleProject> OwnEffects => effects.Where(effect => effect.IsOwn).Select(effect => effect.Particles).DistinctBy(particles => particles.Name);

    /// <summary>Whether a ped or one of the game's objects does anything: without it there is nothing to make a clip of.</summary>
    public bool HasKeys => peds.Any(PlaysClip) || objects.Any(PlaysClip);

    /// <summary>Whether a ped or object has a clip of its own in the game. A ped that only closes its hand round something has one too.</summary>
    public bool PlaysClip(Gta6ScenePart part) => part switch
    {
        Gta6ScenePed ped => ped.Acts || ShapedHands(ped).Any() || objects.Any(thing => thing.Kind == Gta6ObjectKind.Weapon && thing.Holds.Any(hold => hold.On == ped.Name && Gta6HandPose.IsHand(hold.Spot))),
        Gta6SceneObject thing => thing.PlaysClip,
        _ => false,
    };

    /// <summary>A ped's hands that have a shape while they hold something, each with the hold: of the hand itself, or of what it has.</summary>
    public IEnumerable<(string Hand, Gta6Hold Hold)> ShapedHands(Gta6ScenePed ped) => ped.Holds.Concat<Gta6Hold>(objects.SelectMany(thing => thing.Holds).Where(hold => hold.On == ped.Name))
        .Where(hold => hold.HandPose != null && Gta6HandPose.IsHand(hold.Holding)).Select(hold => (hold.Holding!, hold));

    /// <summary>The hold a hand has its shape from alone at a frame: the keys of its fingers don't show then.</summary>
    public Gta6Hold? ShapedBy(Gta6ScenePed ped, string hand, int frame) => ShapedHands(ped).LastOrDefault(shaped => shaped.Hand == hand && shaped.Hold.Closed(frame) >= 1).Hold;

    /// <summary>Whether nothing in it has a time yet: no keys, holds, effects or cuts. Then it can take the length and frame rate of the first clip that is put on.</summary>
    public bool IsEmpty => !Parts.Any(part => part is Gta6SceneCamera ? part.Keys.Count > 0 : part.Acts) && cuts.Keys.All(frame => frame == 0);

    public Gta6ScenePed? Ped(string name) => peds.Find(ped => ped.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public Gta6SceneObject? Object(string name) => objects.Find(thing => thing.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public Gta6SceneEffect? Effect(string name) => effects.Find(effect => effect.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public Gta6SceneCamera? Camera(string name) => cameras.Find(camera => camera.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public Gta6ScenePart? Part(string name) => (Gta6ScenePart?)Ped(name) ?? (Gta6ScenePart?)Object(name) ?? (Gta6ScenePart?)Effect(name) ?? Camera(name);

    /// <summary>The camera that is on at a frame; null for the player's own.</summary>
    public Gta6SceneCamera? CameraAt(float frame) => cuts.LastOrDefault(cut => cut.Key <= frame).Value is { } name ? Camera(name) : null;

    /// <summary>What the scene is seen through from its first frame to its last one, each camera from one frame to another; null for the player's own.</summary>
    public IReadOnlyList<(int From, int To, string? Camera)> Film
    {
        get
        {
            (int From, string? Camera)[] starts = [.. cuts.Where(cut => cut.Key <= lastFrame).Select(cut => (cut.Key, cut.Value))];
            if (starts.Length == 0 || starts[0].From > 0)
                starts = [(0, null), .. starts];
            return [.. starts.Select((start, i) => (start.From, i + 1 < starts.Length ? starts[i + 1].From : lastFrame, start.Camera))];
        }
    }

    /// <summary>
    /// Whether a ped sits in an object or holds on to it. A preview shows such an object as if of glass: it is around the ped, or
    /// before it. What a hand carries is neither.
    /// </summary>
    public bool IsUsed(Gta6SceneObject thing) => thing.Holds.Count == 0 && thing.Kind != Gta6ObjectKind.Weapon && peds.Any(ped => ped.SeatOf == thing.Name || ped.Holds.Any(hold => hold.On == thing.Name));

    /// <summary>The clip dictionary the animation is installed as: one of its own, so that installing it leaves the others.</summary>
    public string DictionaryName => "builder_" + Gta6AnimationImporter.ClipName(Name);

    /// <summary>
    /// A ped's or object's clip: the animation's name, with the object's, or the ped's when there are several, as the game names its own
    /// pairs (<c>hug_ped1</c>, <c>base_treadmill</c>).
    /// </summary>
    public string ClipName(Gta6ScenePart part) => Gta6AnimationImporter.ClipName(Name) + (part is Gta6SceneObject || peds.Count > 1 ? "_" + part.Name : "");

    /// <summary>The last frame shown. Keys after it are kept, so that a clip made longer again has them.</summary>
    public int LastFrame
    {
        get => lastFrame;
        set => lastFrame = value is >= 1 and < MostFrames ? value : throw new ArgumentOutOfRangeException(nameof(value), $"A clip has 2 to {MostFrames} frames.");
    }

    public float FramesPerSecond
    {
        get => framesPerSecond;
        set => framesPerSecond = value is > 0 and <= 240 ? value : throw new ArgumentOutOfRangeException(nameof(value), "Frames per second must be between 1 and 240.");
    }

    public float Duration => LastFrame / FramesPerSecond;

    // ------------------------------------------------------------------ parts

    /// <summary>Adds a ped, named after the first free number and in its place: the first ped is the player, and the one meant when none is named.</summary>
    public Gta6ScenePed AddPed(bool female)
    {
        if (peds.Count >= MostPeds)
            throw new ArgumentException($"An animation has {MostPeds} peds at most.");
        var ped = new Gta6ScenePed { Name = Enumerable.Range(1, MostPeds).Select(number => PedPrefix + number).First(name => Ped(name) == null), Female = female };
        peds.Insert(peds.Count(other => string.CompareOrdinal(other.Name, ped.Name) < 0), ped);
        return ped;
    }

    /// <summary>Adds an object; without a <paramref name="name"/> it is named after what it is.</summary>
    public Gta6SceneObject AddObject(Gta6ObjectKind kind, string? model, string? name = null)
    {
        if (objects.Count >= MostObjects)
            throw new ArgumentException($"An animation has {MostObjects} objects at most.");
        if ((kind == Gta6ObjectKind.Box) != string.IsNullOrWhiteSpace(model))
            throw new ArgumentException(kind == Gta6ObjectKind.Box ? "A box has a size, not a model." : $"Say which {kind.ToString().ToLowerInvariant()}: its name in the game.");
        if (kind == Gta6ObjectKind.Weapon)
            model = Gta6SceneWeapons.FullName(model!);
        string start = name ?? Gta6AnimationImporter.ClipName(kind == Gta6ObjectKind.Weapon ? model![Gta6SceneWeapons.Prefix.Length..] : model ?? "box");
        var thing = new Gta6SceneObject { Name = name == null ? Free(start) : CheckedName(name, null), Kind = kind, Model = model?.Trim().ToLowerInvariant() };
        objects.Add(thing);
        return thing;
    }

    /// <summary>Adds an effect; without a <paramref name="name"/> it is named after what it plays.</summary>
    /// <param name="own">Whether it is played with its changes, under the project's name.</param>
    public Gta6SceneEffect AddEffect(Gta6ParticleProject particles, bool own, string? name = null)
    {
        if (effects.Count >= MostEffects)
            throw new ArgumentException($"An animation has {MostEffects} effects at most.");
        string start = Gta6AnimationImporter.ClipName(own ? particles.Name : particles.Effect);
        var effect = new Gta6SceneEffect { Name = name == null ? Free(start) : CheckedName(name, null), Particles = particles, IsOwn = own };
        effects.Add(effect);
        Give(effect, particles, own);
        return effect;
    }

    /// <summary>Has an effect play another one. Those of the scene that play the same own effect get its changes too: it is one in the game.</summary>
    public void SetParticles(Gta6SceneEffect effect, Gta6ParticleProject particles, bool own, Gta6SceneAssets assets)
    {
        Give(effect, particles, own);
        foreach (var ends in effects.Where(other => other.To != null && !assets.Made(other).Effect.Loops))
            ends.To = null;
    }

    void Give(Gta6SceneEffect effect, Gta6ParticleProject particles, bool own)
    {
        (effect.Particles, effect.IsOwn) = (particles, own);
        if (own)
            foreach (var same in effects.Where(other => other.IsOwn && other.Particles.Name == particles.Name))
                same.Particles = particles;
    }

    /// <summary>Adds a camera. The scene isn't seen through it before there is a cut to it.</summary>
    public Gta6SceneCamera AddCamera(string? name = null)
    {
        if (cameras.Count >= MostCameras)
            throw new ArgumentException($"An animation has {MostCameras} cameras at most.");
        var camera = new Gta6SceneCamera { Name = name == null ? Free("camera") : CheckedCameraName(name, null) };
        cameras.Add(camera);
        return camera;
    }

    /// <summary>Shows the scene through a camera from a frame on, until the next cut; through the player's own without one.</summary>
    public void Cut(int frame, Gta6SceneCamera? camera)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        cuts[frame] = camera?.Name;
    }

    /// <summary>Takes a cut away: what was seen before it goes on. False when there is none at the frame.</summary>
    public bool RemoveCut(int frame) => cuts.Remove(frame);

    /// <summary>Has a cut come at another frame. One that is there already is replaced.</summary>
    public void MoveCut(int from, int to)
    {
        var camera = cuts[from] is { } name ? Camera(name) : null;
        cuts.Remove(from);
        Cut(to, camera);
    }

    string Free(string name)
    {
        string free = name;
        for (int n = 2; Part(free) != null || IsPedName(free); n++)
            free = $"{name}{n}";
        return free;
    }

    static bool IsPedName(string name) => name.StartsWith(PedPrefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(PedPrefix.Length), out _);

    string CheckedName(string name, Gta6ScenePart? part)
    {
        string plain = Gta6AnimationImporter.ClipName(name);
        if (IsPedName(plain))
            throw new ArgumentException($"\"{plain}\" is a ped's name.");
        return Part(plain) is { } taken && taken != part ? throw new ArgumentException($"The scene has a \"{plain}\" already.") : plain;
    }

    string CheckedCameraName(string name, Gta6SceneCamera? camera) => CheckedName(name, camera) is var plain && plain is PlayersCamera or NoCut or AllCuts
        ? throw new ArgumentException($"A camera can't be called \"{plain}\".") : plain;

    /// <summary>Renames an object, effect or camera; what is seated in it, held on it, looks at it or plays on it stays so, and cuts go on to it.</summary>
    public void Rename(Gta6ScenePart part, string name)
    {
        if (part is Gta6ScenePed)
            throw new ArgumentException($"Peds have the names {PedPrefix}1 to {PedPrefix}{MostPeds}.");
        string old = part.Name;
        part.Name = part is Gta6SceneCamera camera ? CheckedCameraName(name, camera) : CheckedName(name, part);
        foreach (var ped in peds)
        {
            if (ped.SeatOf == old)
                ped.SeatOf = part.Name;
            for (int i = 0; i < ped.Holds.Count; i++)
                if (ped.Holds[i].On == old)
                    ped.Holds[i] = ped.Holds[i] with { On = part.Name };
            for (int i = 0; i < ped.Looks.Count; i++)
                if (ped.Looks[i].On == old)
                    ped.Looks[i] = ped.Looks[i] with { On = part.Name };
        }
        foreach (var other in objects)
            other.ChangeHolds(hold => hold.On == old ? hold with { On = part.Name } : hold);
        foreach (var other in Parts.OfType<Gta6TurnedPart>().Where(other => other.On == old))
            other.On = part.Name;
        foreach (int frame in cuts.Where(cut => cut.Value == old).Select(cut => cut.Key).ToArray())
            cuts[frame] = part.Name;
    }

    /// <summary>
    /// Takes a ped, object, effect or camera out, with the seats and holds the others had on it, their looks at it, the effects that play on it and the
    /// cuts to it. A camera that goes with it stays; to have it stay where it is, let it go before (<see cref="Gta6Scene.GoWith"/>).
    /// </summary>
    public void Remove(Gta6ScenePart part)
    {
        if (part is Gta6ScenePed && peds.Count == 1)
            throw new ArgumentException("An animation has one ped at least.");
        peds.RemoveAll(ped => ped == part);
        objects.RemoveAll(thing => thing == part);
        effects.RemoveAll(effect => effect == part || effect.On == part.Name);
        cameras.RemoveAll(camera => camera == part);
        foreach (var camera in cameras.Where(camera => camera.On == part.Name))
            camera.On = camera.Spot = null;
        foreach (int frame in cuts.Where(cut => cut.Value == part.Name).Select(cut => cut.Key).ToArray())
            cuts.Remove(frame);
        foreach (var ped in peds)
        {
            ped.Holds.RemoveAll(hold => hold.On == part.Name);
            ped.Looks.RemoveAll(look => look.On == part.Name);
            if (ped.SeatOf == part.Name)
                ped.SeatOf = ped.Seat = null;
        }
        foreach (var thing in objects)
            thing.Release(hold => hold.On == part.Name);
    }

    public Gta6AnimationProject Clone()
    {
        var copy = new Gta6AnimationProject { Name = Name, Author = Author, FootSteps = FootSteps, Play = Play, LastFrame = LastFrame, FramesPerSecond = FramesPerSecond };
        copy.peds.Clear();
        copy.peds.AddRange(peds.Select(ped => ped.Clone()));
        copy.objects.AddRange(objects.Select(thing => thing.Clone()));
        copy.effects.AddRange(effects.Select(effect => effect.Clone()));
        copy.cameras.AddRange(cameras.Select(camera => camera.Clone()));
        foreach (var (frame, camera) in cuts)
            copy.cuts.Add(frame, camera);
        return copy;
    }

    // ------------------------------------------------------------------ file

    sealed record SavedKey(int Frame, float[] Rotation, float[]? Offset, Gta6KeyEase Ease);
    sealed record SavedHold(string Limb, int From, int To, string? On, string? Spot, float[] Point, float[]? Turn, string? Hand);
    sealed record SavedObjectHold(int From, int To, string? On, string? Spot, float[] Point, float[] Turn, bool Thrown, bool Falls, string? Hand);
    sealed record SavedPed(string Name, bool Female, bool Climbs, float[]? At, float Heading, string? SeatOf, string? Seat, Dictionary<string, SavedKey[]> Bones, SavedHold[]? Holds,
        SavedLook[]? Looks = null);
    sealed record SavedLook(int From, int To, string? On, string? Spot, float[]? Point);
    sealed record SavedObject(string Name, Gta6ObjectKind Kind, string? Model, float[]? Size, float[]? At, float Heading, SavedKey[]? Keys, SavedObjectHold[]? Holds,
        Dictionary<string, SavedKey[]>? Parts = null, bool? InWorld = null, bool? EngineOn = null);
    // The game's effect by its dictionary and name, or an own one as the Particle Builder saves it.
    sealed record SavedEffect(string Name, string? Dictionary, string? Effect, JsonNode? Own, int From, int? To, float Scale, string? On, string? Spot, float[]? At, float Heading, float[]? Turn);
    sealed record SavedCamera(string Name, float FieldOfView, float[]? At, float Heading, float[]? Turn, Dictionary<string, SavedKey[]>? Keys, string? On = null, string? Spot = null);
    sealed record SavedCut(int Frame, string? Camera);
    // Female and Bones are version 1's only ped.
    sealed record SavedProject(int Version, string Name, bool FootSteps, float FramesPerSecond, int LastFrame, SavedPed[]? Peds, SavedObject[]? Objects,
        Gta6PlaySettings? Play = null, bool? Female = null, Dictionary<string, SavedKey[]>? Bones = null, SavedEffect[]? Effects = null,
        SavedCamera[]? Cameras = null, SavedCut[]? Cuts = null, string? Author = null);

    public string Save() => JsonSerializer.Serialize(new SavedProject(Version, Name, FootSteps, FramesPerSecond, LastFrame,
        [.. peds.Select(ped => new SavedPed(ped.Name, ped.Female, ped.Climbs, Saved(ped.At), ped.Heading, ped.SeatOf, ped.Seat, ped.Keys.ToDictionary(item => item.Key, item => Saved(item.Value)),
            ped.Holds.Count == 0 ? null : [.. ped.Holds.Select(hold => new SavedHold(hold.Limb, hold.From, hold.To, hold.On, hold.Spot, SavedPoint(hold.Point), hold.Turn is { } turn ? Saved(turn) : null, hold.HandPose?.Name))],
            ped.Looks.Count == 0 ? null : [.. ped.Looks.Select(look => new SavedLook(look.From, look.To, look.On, look.Spot, Saved(look.Point)))]))],
        objects.Count == 0 ? null : [.. objects.Select(thing => new SavedObject(thing.Name, thing.Kind, thing.Model, thing.Kind == Gta6ObjectKind.Box ? Saved(thing.Size) : null, Saved(thing.At),
            thing.Heading, thing.Keys.TryGetValue(Gta6SceneObject.Track, out var track) ? Saved(track) : null,
            thing.Holds.Count == 0 ? null : [.. thing.Holds.Select(hold => new SavedObjectHold(hold.From, hold.To, hold.On, hold.Spot, SavedPoint(hold.Point), Saved(hold.Turn), hold.Thrown, hold.Falls, hold.HandPose?.Name))],
            thing.Keys.Keys.All(bone => bone == Gta6SceneObject.Track) ? null : thing.Keys.Where(item => item.Key != Gta6SceneObject.Track).ToDictionary(item => item.Key, item => Saved(item.Value)),
            thing.InWorld ? true : null, thing.EngineOn ? true : null))],
        Play == Gta6PlaySettings.Default ? null : Play, Effects: effects.Count == 0 ? null : [.. effects.Select(Saved)],
        Cameras: cameras.Count == 0 ? null : [.. cameras.Select(camera => new SavedCamera(camera.Name, camera.FieldOfView, Saved(camera.At), camera.Heading, SavedTurn(camera),
            camera.Keys.Count == 0 ? null : camera.Keys.ToDictionary(item => item.Key, item => Saved(item.Value)), camera.On, camera.Spot))],
        Cuts: cuts.Count == 0 ? null : [.. cuts.Select(cut => new SavedCut(cut.Key, cut.Value))], Author: Author), Json);

    static SavedEffect Saved(Gta6SceneEffect effect)
    {
        var particles = effect.Particles;
        return new SavedEffect(effect.Name, effect.IsOwn ? null : particles.Dictionary, effect.IsOwn ? null : particles.Effect, effect.IsOwn ? JsonNode.Parse(particles.Save()) : null,
            effect.From, effect.To, effect.Scale, effect.On, effect.Spot, Saved(effect.At), effect.Heading, SavedTurn(effect));
    }

    static SavedKey[] Saved(SortedList<int, Gta6PoseKey> track) => [.. track.Select(key => new SavedKey(key.Key, Saved(key.Value.Rotation), Saved(key.Value.Offset), key.Value.Ease))];
    static float[]? SavedTurn(Gta6TurnedPart part) => part.Turn == Quaternion.Identity ? null : Saved(part.Turn);
    static float[] Saved(Quaternion turn) => [turn.X, turn.Y, turn.Z, turn.W];
    static float[]? Saved(Vector3 place) => place == Vector3.Zero ? null : SavedPoint(place);
    static float[] SavedPoint(Vector3 place) => [place.X, place.Y, place.Z];

    public static Gta6AnimationProject Load(string text)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedProject>(text, Json);
            if (saved is not { Version: >= FirstVersion, Name: not null })
                throw new InvalidDataException("This is not an animation project.");
            if (saved.Version > Version)
                throw new InvalidDataException("This animation project was made with a newer OpenSix.");
            var project = new Gta6AnimationProject
            {
                Name = saved.Name, Author = saved.Author, FootSteps = saved.FootSteps, Play = (saved.Play ?? Gta6PlaySettings.Default).Checked(), FramesPerSecond = saved.FramesPerSecond, LastFrame = saved.LastFrame,
            };
            var savedPeds = saved.Version == FirstVersion ? [new SavedPed(PedPrefix + "1", saved.Female == true, false, null, 0, null, null, saved.Bones!, null)] : saved.Peds!;
            if (savedPeds.Length is 0 or > MostPeds)
                throw new InvalidDataException($"An animation project has 1 to {MostPeds} peds.");
            project.peds.Clear();
            foreach (var thing in saved.Objects ?? [])
                project.ReadObject(thing);
            foreach (var ped in savedPeds)
                project.ReadPed(ped);
            foreach (var effect in saved.Effects ?? [])
                project.ReadEffect(effect);
            foreach (var camera in saved.Cameras ?? [])
                project.ReadCamera(camera);
            foreach (var cut in saved.Cuts ?? [])
                project.Cut(cut.Frame, cut.Camera == null ? null : project.Camera(cut.Camera) ?? throw new InvalidDataException($"The animation project cuts to a camera \"{cut.Camera}\", which it does not have."));
            project.CheckReferences();
            return project;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NullReferenceException)
        {
            throw new InvalidDataException($"The animation project can't be read. {error.Message}", error);
        }
    }

    void ReadPed(SavedPed saved)
    {
        if (!IsPedName(saved.Name) || Ped(saved.Name) != null)
            throw new InvalidDataException($"The animation project's ped \"{saved.Name}\" has no name of its own.");
        var ped = new Gta6ScenePed { Name = saved.Name, Female = saved.Female, Climbs = saved.Climbs, At = ReadPlace(saved.At, saved.Name), Heading = saved.Heading, SeatOf = saved.SeatOf, Seat = saved.Seat };
        foreach (var (bone, track) in saved.Bones)
            ReadKeys(ped, bone, track);
        foreach (var hold in saved.Holds ?? [])
            ped.Holds.Add(new Gta6LimbHold(hold.Limb, hold.From, hold.To, hold.On, hold.Spot, ReadPlace(hold.Point, hold.Limb), hold.Turn == null ? null : ReadTurn(hold.Turn, hold.Limb)) { HandPose = ReadHandPose(hold.Hand) });
        foreach (var look in saved.Looks ?? [])
            ped.Looks.Add(new Gta6Look(look.From, look.To, look.On, look.Spot, ReadPlace(look.Point, saved.Name)));
        peds.Add(ped);
    }

    void ReadObject(SavedObject saved)
    {
        var thing = AddObject(saved.Kind, saved.Model, saved.Name);
        (thing.At, thing.Heading, thing.InWorld, thing.EngineOn) = (ReadPlace(saved.At, saved.Name), saved.Heading, saved.InWorld == true, saved.EngineOn == true && thing.Kind == Gta6ObjectKind.Vehicle);
        if (saved.Size != null)
            thing.Size = ReadPlace(saved.Size, saved.Name);
        ReadKeys(thing, Gta6SceneObject.Track, saved.Keys ?? []);
        foreach (var (bone, track) in saved.Parts ?? [])
            ReadKeys(thing, bone, track);
        foreach (var hold in saved.Holds ?? [])
            thing.Hold(new Gta6ObjectHold(hold.From, hold.To, hold.On, hold.Spot, ReadPlace(hold.Point, saved.Name), ReadTurn(hold.Turn, saved.Name), hold.Thrown, hold.Falls) { HandPose = ReadHandPose(hold.Hand) });
    }

    void ReadEffect(SavedEffect saved)
    {
        var particles = saved.Own is { } own ? Gta6ParticleProject.Load(own.ToJsonString())
            : new Gta6ParticleProject { Dictionary = saved.Dictionary ?? "", Effect = saved.Effect is { Length: > 0 } name ? name : throw new InvalidDataException($"The animation project's {saved.Name} plays no effect.") };
        if (saved.Scale is not (>= Gta6SceneEffect.LeastScale and <= Gta6SceneEffect.MostScale) || saved.From < 0 || saved.To < saved.From)
            throw new InvalidDataException($"The animation project's {saved.Name} is damaged.");
        var effect = AddEffect(particles, saved.Own != null, saved.Name);
        (effect.From, effect.To, effect.Scale, effect.On, effect.Spot) = (saved.From, saved.To, saved.Scale, saved.On, saved.Spot);
        ReadPlaced(effect, saved.At, saved.Heading, saved.Turn);
    }

    void ReadCamera(SavedCamera saved)
    {
        var camera = AddCamera(saved.Name);
        (camera.FieldOfView, camera.On, camera.Spot) = (Gta6SceneCamera.Checked(saved.FieldOfView), saved.On, saved.Spot);
        ReadPlaced(camera, saved.At, saved.Heading, saved.Turn);
        foreach (var (bone, track) in saved.Keys ?? [])
            ReadKeys(camera, bone, track);
        if (camera.Keys.Keys.Except(Gta6SceneCamera.Tracks).Any())
            throw new InvalidDataException($"The animation project's {saved.Name} is damaged: a camera has no such keys.");
        if (camera.Keys.TryGetValue(Gta6SceneCamera.Zoom, out var zoom))
            foreach (var key in zoom.Values)
                Gta6SceneCamera.Checked(key.Offset.X);
    }

    static void ReadPlaced(Gta6TurnedPart part, float[]? at, float heading, float[]? turn) =>
        (part.At, part.Heading, part.Turn) = (ReadPlace(at, part.Name), heading, turn == null ? Quaternion.Identity : ReadTurn(turn, part.Name));

    // Seats and holds are on parts the project has, and holds are of limbs.
    void CheckReferences()
    {
        bool Missing(string? on) => on != null && Part(on) is null or Gta6TurnedPart;
        foreach (var thing in objects)
            if (thing.Holds.Any(hold => hold.To < hold.From || Missing(hold.On)))
                throw new InvalidDataException($"The animation project's {thing.Name} is held by something the project does not have.");
        foreach (var ped in peds.Where(ped => ped.Looks.Any(look => look.To < look.From || look.On != null && Part(look.On) == null)))
            throw new InvalidDataException($"The animation project's {ped.Name} looks at something the project does not have.");
        foreach (var ped in peds)
            if (ped.SeatOf != null && (Object(ped.SeatOf) == null || ped.Seat == null) || ped.Holds.Any(hold => !Gta6LimbReach.Limbs.Contains(hold.Limb) || Missing(hold.On)))
                throw new InvalidDataException($"The animation project's {ped.Name} is held or seated on something the project does not have.");
        foreach (var effect in effects)
            if (effect.On != null && (Part(effect.On) is not { CarriesEffects: true } on || on is Gta6ScenePed && effect.Spot == null))
                throw new InvalidDataException($"The animation project's {effect.Name} plays on something the project does not have.");
        foreach (var camera in cameras)
            if (Missing(camera.On) || camera is { On: null, Spot: not null })
                throw new InvalidDataException($"The animation project's {camera.Name} goes with something the project does not have.");
    }

    static void ReadKeys(Gta6ScenePart part, string bone, SavedKey[] track)
    {
        foreach (var key in track)
            part.SetKey(new Gta6KeyPlace(bone, key.Frame), new Gta6PoseKey(ReadTurn(key.Rotation, bone), ReadPlace(key.Offset, bone), key.Ease));
    }

    static Gta6HandPose? ReadHandPose(string? name) => name == null ? null : Gta6HandPose.Find(name);

    static Quaternion ReadTurn(float[] r, string of) => r is { Length: 4 } && r.All(float.IsFinite) && new Vector4(r[0], r[1], r[2], r[3]).LengthSquared() > 1e-6f
        ? Gta6KeyTracks.Unit(new Quaternion(r[0], r[1], r[2], r[3])) : throw new InvalidDataException($"The animation project's {of} is damaged: a rotation is four numbers.");

    static Vector3 ReadPlace(float[]? p, string of) => p == null ? Vector3.Zero : p is { Length: 3 } && p.All(float.IsFinite)
        ? new Vector3(p[0], p[1], p[2]) : throw new InvalidDataException($"The animation project's {of} is damaged: a place is three numbers.");

    // ------------------------------------------------------------------ angles

    /// <summary>A rotation as degrees about X, then Y, then Z.</summary>
    public static Vector3 ToAngles(Quaternion q) => new Vector3(
        MathF.Atan2(2 * (q.W * q.X + q.Y * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y)),
        MathF.Asin(Math.Clamp(2 * (q.W * q.Y - q.Z * q.X), -1, 1)),
        MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z))) * (180 / MathF.PI);

    public static Quaternion FromAngles(Vector3 degrees)
    {
        var angles = degrees * (MathF.PI / 180);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X));
    }
}
