using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a <see cref="Gta6AnimationEdit"/> does.</summary>
public enum Gta6EditKind { Set, Key, Spin, Delete, Move, Copy, Add, Remove, Hold, Release, Pose, Take, Loop, Cut, Mirror, Look, Shoot }

/// <summary>The peds an animation is made on.</summary>
public enum Gta6PlayerPed { Jason, Lucia }

/// <summary>What an edit can add to a scene.</summary>
public enum Gta6SceneThing { Ped, Box, Vehicle, Prop, Effect, Camera, Weapon }

/// <summary>What an edit did, in words, and the part of the scene and the key it is best seen at.</summary>
public sealed record Gta6EditResult(string Text, string? Who = null, string? Bone = null, int? Frame = null);

/// <summary>
/// One change of an animation project as the command line gives it, alone or as JSON in a list: <c>set</c> changes the
/// settings, <c>key</c> poses a bone or an object's part at a frame or places a camera, <c>spin</c> turns one round and round, <c>delete</c>,
/// <c>move</c> and <c>copy</c> work on keys that exist, <c>add</c> and <c>remove</c> change who and what is in the scene (<c>set</c> with <c>who</c> changes
/// where one is and what), <c>hold</c> and <c>release</c> keep hands and feet on a point and objects in a hand, <c>pose</c> takes a ready pose (<see cref="Gta6ReadyPose"/>) or a hand's shape (<see cref="Gta6HandPose"/>), <c>take</c> a movement from a clip,
/// <c>loop</c> makes the end of a ped, an object or all of them go over into the start, <c>cut</c> shows the scene through a camera from a frame on, <c>mirror</c> swaps a ped's
/// left and right at a frame, from one to another or all the time, <c>look</c> has its head follow something, and <c>shoot</c> has a weapon shoot.
/// </summary>
public sealed partial record Gta6AnimationEdit
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public required Gta6EditKind Op { get; init; }

    /// <summary>
    /// The ped, object, effect or camera meant, by its name in the scene: the first ped when none is given. For <c>cut</c> also
    /// <c>player</c>, the game's own camera, and <c>none</c>, which takes the cut away.
    /// </summary>
    public string? Who { get; init; }

    // set, for the animation; Name with Who renames an object, effect or camera
    public string? Name { get; init; }
    /// <summary>Who made the animation; an empty text for nobody named.</summary>
    public string? Author { get; init; }
    public int? LastFrame { get; init; }
    public float? Fps { get; init; }
    public bool? Footsteps { get; init; }

    // set, for how the game plays it (Gta6PlaySettings)
    public Gta6PlayPart? Part { get; init; }
    public bool? Loops { get; init; }
    public bool? KeepsPose { get; init; }
    public bool? StopsWhenMoving { get; init; }
    public float? Speed { get; init; }
    public float? BlendIn { get; init; }
    public float? BlendOut { get; init; }

    /// <summary>Bits to add to the game's four flag fields: play, task, limbs and physics.</summary>
    public ulong[]? Flags { get; init; }

    // add
    public Gta6SceneThing? What { get; init; }

    // add and set, for a ped or an object
    public Gta6PlayerPed? Ped { get; init; }

    /// <summary>The game's name of a vehicle, prop or weapon.</summary>
    public string? Model { get; init; }

    /// <summary>A box's width, depth and height in metres.</summary>
    public float[]? Size { get; init; }

    /// <summary>Where it stands in the scene, in metres, Z over the ground. An effect or camera that is on something: from there. A key of a camera has it as well.</summary>
    public float[]? At { get; init; }

    /// <summary>Degrees about the vertical, counterclockwise from above; 0 faces as the first ped does.</summary>
    public float? Heading { get; init; }

    /// <summary>The seat a ped takes: <c>car/seat_dside_f</c>, <c>car</c> for its driver's, or an empty text to stand up.</summary>
    public string? Seat { get; init; }

    /// <summary>Whether the game carries the ped up and down with the clip.</summary>
    public bool? Climbs { get; init; }

    /// <summary>For a vehicle or prop: whether the game has it there already, so that the scene is played at that one.</summary>
    public bool? InWorld { get; init; }

    /// <summary>For a vehicle: whether its engine runs in the game (<see cref="Gta6SceneObject.EngineOn"/>).</summary>
    public bool? EngineOn { get; init; }

    // add and set, for an effect: also On and Spot, From and To (less than 0: until it ends), and Turn
    /// <summary>One of the game's effects as <c>dictionary/effect</c>, or a Particle Builder file, whose effect goes into the scene.</summary>
    public string? Effect { get; init; }

    /// <summary>How many times larger an effect is.</summary>
    public float? Scale { get; init; }

    // add, set and key, for a camera: also At and Turn; add takes the Frame it is on from; add and set take On and Spot, what it goes with (an empty On: nothing). look, for a ped, from
    // frame From to To
    /// <summary>What it is to look at: a ped or thing by its name, a bone or spot of one (<c>ped1/Head</c>), or a point <c>x,y,z</c> of the scene, Z over the ground.</summary>
    [JsonConverter(typeof(TextOrNumbers))]
    public string? LookAt { get; init; }

    /// <summary>How much it sees: the degrees from the lower edge of the picture to the upper one.</summary>
    public float? Fov { get; init; }

    // key, spin, hold
    /// <summary>The bone, or the part of an object (<see cref="Gta6ModelParts"/>); the whole object without one.</summary>
    public string? Bone { get; init; }
    public int? Frame { get; init; }

    /// <summary>
    /// The bone's turn from its rest pose: degrees about its own X, Y and Z axes. An effect's: from how it is when it isn't turned. A
    /// camera's: how far it is tilted down, leans and is turned to the left of where a ped looks.
    /// </summary>
    public float[]? Turn { get; init; }

    /// <summary>Degrees to turn the bone further about its own axes, from the pose it has at the frame.</summary>
    public float[]? TurnBy { get; init; }

    /// <summary>Where the bone is to point: up, down, left, right, forward, back (the ped's own), or a direction "x,y,z".</summary>
    [JsonConverter(typeof(TextOrNumbers))]
    public string? Aim { get; init; }

    /// <summary>The place of the root, an object or a part of one, from where it rests, in metres.</summary>
    public float[]? Place { get; init; }

    /// <summary>Where a hand or foot is to be in the scene, in metres: the arm or leg is keyed to reach it.</summary>
    public float[]? Reach { get; init; }

    public Gta6KeyEase? Ease { get; init; }

    // spin: from frame From to To
    /// <summary>What to turn about: x, y or z of the bone's own, or a direction as for <see cref="Aim"/>; counterclockwise when it points at you.</summary>
    [JsonConverter(typeof(TextOrNumbers))]
    public string? Axis { get; init; }

    /// <summary>How many turns; 0.25 is a quarter, and less than nothing goes the other way. One without it.</summary>
    public float? Turns { get; init; }

    // hold: from frame From to To
    /// <summary>The ped or object a hand or foot (Bone) of a ped holds on, or that an object is held by; the scene itself when none is given. For an effect an empty text is the scene.</summary>
    public string? On { get; init; }

    /// <summary>A bone of it, such as <c>steeringwheel</c> or <c>R_Hand</c>. A ped has an object or effect in its right hand without one.</summary>
    public string? Spot { get; init; }

    /// <summary>Where to hold, from there, in metres; without it and without a spot the limb or object stays where it is at the first frame.</summary>
    public float[]? Point { get; init; }

    /// <summary>For an object: whether it stays as it is at the first frame, and isn't put into the hand.</summary>
    public bool? Keep { get; init; }

    /// <summary>For an object: whether it comes there through the air from where it was let go before.</summary>
    public bool? Thrown { get; init; }

    /// <summary>For an object: whether it falls to the ground when it is let go.</summary>
    public bool? Falls { get; init; }

    /// <summary>The shape the hand has meanwhile that holds on or has the object, such as <c>grip</c> (<see cref="Gta6HandPose"/>); as its keys have it without one.</summary>
    public string? Hand { get; init; }

    // pose
    /// <summary>A pose of the body, or a shape for the hand that <see cref="Bone"/> names, or for both hands without one.</summary>
    public string? Pose { get; init; }

    // take: from frame From to To of a clip, as that counts them (one pose when both are the same), put on from Frame on
    /// <summary>The clip dictionary to take from: one of the game's by its name, or an animation file.</summary>
    public string? Clips { get; init; }

    /// <summary>The clip's name; not needed for a dictionary of one.</summary>
    public string? Clip { get; init; }

    /// <summary>
    /// The clips of those the ped does it with, from the same dictionary: the scene's next peds take them, are placed as the clips
    /// have them to it, and are added where there are none.
    /// </summary>
    public string[]? With { get; init; }

    /// <summary>How near to the clip its keys stay, in centimetres: nearer takes more keys.</summary>
    public float? Accuracy { get; init; }

    /// <summary>Whether to take one round alone of a movement that goes on and on, such as two steps of a walk, and to make it loop.</summary>
    public bool? Cycle { get; init; }

    // loop
    /// <summary>How many of the last frames lose their keys, for a ped or object to go back to how it starts.</summary>
    public int? Frames { get; init; }

    // delete, move, copy, release: the bones (all when none are given) and frames they take; take: the bones, each with what it carries
    public string[]? Bones { get; init; }
    public int? From { get; init; }
    public int? To { get; init; }

    /// <summary>The frames to move keys by.</summary>
    public int? By { get; init; }

    static readonly string[] OfParts = [nameof(Name), nameof(Ped), nameof(Model), nameof(Size), nameof(At), nameof(Heading), nameof(Seat), nameof(Climbs), nameof(InWorld), nameof(EngineOn),
        nameof(Effect), nameof(Scale), nameof(On), nameof(Spot), nameof(From), nameof(To), nameof(LookAt), nameof(Turn), nameof(Fov)];

    // What each kind of edit reads.
    static readonly Dictionary<Gta6EditKind, string[]> Reads = new()
    {
        [Gta6EditKind.Set] = [nameof(Who), .. OfParts, nameof(TurnBy), nameof(Author), nameof(LastFrame), nameof(Fps), nameof(Footsteps), nameof(Part), nameof(Loops), nameof(KeepsPose), nameof(StopsWhenMoving),
            nameof(Speed), nameof(BlendIn), nameof(BlendOut), nameof(Flags)],
        [Gta6EditKind.Add] = [nameof(What), .. OfParts, nameof(Frame)],
        [Gta6EditKind.Remove] = [nameof(Who)],
        [Gta6EditKind.Key] = [nameof(Who), nameof(Bone), nameof(Frame), nameof(Turn), nameof(TurnBy), nameof(Aim), nameof(Place), nameof(Reach), nameof(Ease), nameof(At), nameof(LookAt), nameof(Heading), nameof(Fov)],
        [Gta6EditKind.Spin] = [nameof(Who), nameof(Bone), nameof(Axis), nameof(Turns), nameof(From), nameof(To)],
        [Gta6EditKind.Delete] = [nameof(Who), nameof(Bones), nameof(From), nameof(To)],
        [Gta6EditKind.Move] = [nameof(Who), nameof(Bones), nameof(From), nameof(To), nameof(By)],
        [Gta6EditKind.Copy] = [nameof(Who), nameof(Bones), nameof(From), nameof(To)],
        [Gta6EditKind.Hold] = [nameof(Who), nameof(Bone), nameof(On), nameof(Spot), nameof(Point), nameof(From), nameof(To), nameof(Turn), nameof(Keep), nameof(Thrown), nameof(Falls), nameof(Hand)],
        [Gta6EditKind.Release] = [nameof(Who), nameof(Bone), nameof(Bones), nameof(From), nameof(To)],
        [Gta6EditKind.Pose] = [nameof(Who), nameof(Pose), nameof(Bone), nameof(Frame)],
        [Gta6EditKind.Take] = [nameof(Who), nameof(Clips), nameof(Clip), nameof(With), nameof(Frame), nameof(From), nameof(To), nameof(Bones), nameof(Accuracy), nameof(Cycle)],
        [Gta6EditKind.Loop] = [nameof(Who), nameof(Frames)],
        [Gta6EditKind.Cut] = [nameof(Who), nameof(Frame)],
        [Gta6EditKind.Mirror] = [nameof(Who), nameof(Frame), nameof(From), nameof(To)],
        [Gta6EditKind.Look] = [nameof(Who), nameof(LookAt), nameof(From), nameof(To)],
        [Gta6EditKind.Shoot] = [nameof(Who), nameof(Frame), nameof(Times), nameof(Every), nameof(Recoil), nameof(Real)],
    };

    static readonly PropertyInfo[] Fields = [.. typeof(Gta6AnimationEdit).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(field => field.Name != nameof(Op))];

    // Says so when something is given that would be left out without a word.
    void CheckFields()
    {
        string[] reads = Reads[Op];
        if (Array.Find(Fields, field => !reads.Contains(field.Name) && field.GetValue(this) != null) is { } unread)
            throw new ArgumentException($"{Word(Op.ToString())} takes no {Word(unread.Name)}, only {string.Join(", ", reads.Select(Word))}.");
    }

    // A point or direction as "x,y,z", which in JSON may be [x,y,z] as other places and turns are.
    sealed class TextOrNumbers : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType == JsonTokenType.StartArray
            ? string.Join(',', JsonSerializer.Deserialize<float[]>(ref reader, options)!.Select(number => number.ToString(CultureInfo.InvariantCulture))) : reader.GetString();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    /// <summary>Edits from a JSON list of them.</summary>
    public static IReadOnlyList<Gta6AnimationEdit> Read(string json)
    {
        const string NoList = "Give the edits as a JSON list: [{\"op\":\"key\",...}, ...].";
        try
        {
            var edits = JsonSerializer.Deserialize<Gta6AnimationEdit[]>(json, Json);
            return edits is { Length: > 0 } && !edits.Contains(null!) ? edits : throw new InvalidDataException(NoList);
        }
        // (What isn't JSON at all is said well enough, with its line, by the reader's own error, which is the inner one then.)
        catch (JsonException error) when (error.InnerException is not JsonException)
        {
            var place = Regex.Match(error.Path ?? "", @"^\$\[(\d+)\](?:\.(\w+))?");
            throw new InvalidDataException(place.Success ? $"Edit {int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture) + 1}: {Wanted(place.Groups[2].Success ? place.Groups[2].Value : nameof(Op))}" : NoList, error);
        }
    }

    // What an edit's field has to be.
    static string Wanted(string name)
    {
        if (typeof(Gta6AnimationEdit).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) is not { } field)
            return $"there is no \"{name}\".";
        var type = Nullable.GetUnderlyingType(field.PropertyType) ?? field.PropertyType;
        string wanted = type.IsEnum ? $"one of {string.Join(", ", Enum.GetNames(type).Select(Word))}" : type == typeof(bool) ? "true or false" : type == typeof(int) ? "a whole number" : type == typeof(float) ? "a number"
            : type == typeof(string[]) ? "a list of names" : type.IsArray ? "a list of numbers, such as [0,-1,0.5]" : field.IsDefined(typeof(JsonConverterAttribute)) ? "a text, or a list of three numbers" : "a text";
        return $"\"{Word(field.Name)}\" has to be {wanted}.";
    }

    static string Word(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>The project with every edit made. One that can't be made stops it, and says which it is.</summary>
    public static Gta6AnimationProject ApplyAll(Gta6AnimationProject project, IReadOnlyList<Gta6AnimationEdit> edits, Gta6SceneAssets assets) =>
        Steps(project, edits, assets)[^1].Project;

    /// <summary>The project after each of the edits, and what that one did.</summary>
    public static IReadOnlyList<(Gta6AnimationProject Project, Gta6EditResult Result)> Steps(Gta6AnimationProject project, IReadOnlyList<Gta6AnimationEdit> edits, Gta6SceneAssets assets)
    {
        var steps = new List<(Gta6AnimationProject Project, Gta6EditResult)>();
        for (int i = 0; i < edits.Count; i++)
        {
            var edited = (i == 0 ? project : steps[^1].Project).Clone();
            try
            {
                steps.Add((edited, edits[i].Apply(edited, assets)));
            }
            catch (ArgumentException error) when (edits.Count > 1)
            {
                throw new ArgumentException($"Edit {i + 1} of {edits.Count} ({JsonSerializer.Serialize(edits[i].Op, Json).Trim('"')}): {error.Message} Nothing was changed.", error);
            }
        }
        return steps;
    }

    public Gta6EditResult Apply(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        CheckFields();
        switch (Op)
        {
            case Gta6EditKind.Set:
                return ApplySettings(project, assets);
            case Gta6EditKind.Add:
                return ApplyAdd(project, assets);
            case Gta6EditKind.Cut:
                return ApplyCut(project);
        }
        var part = Who == null ? project.Peds[0] : project.Part(Who) ?? throw new ArgumentException($"The scene has no \"{Who}\". It has {string.Join(", ", project.Parts.Select(p => p.Name))}.");
        if (part is Gta6SceneEffect && Op != Gta6EditKind.Remove)
            throw new ArgumentException($"{part.Name} is an effect and has no keys: set says where it is, on what, and from when to when.");
        if (part is Gta6SceneCamera && Op is Gta6EditKind.Hold or Gta6EditKind.Release)
            throw new ArgumentException($"{part.Name} is a camera, which nobody holds: key it where it should be.");
        CheckOwn(part);
        switch (Op)
        {
            case Gta6EditKind.Remove:
                if (Who == null)
                    throw new ArgumentException("Say who or what to remove.");
                foreach (var camera in project.Cameras.Where(camera => camera.On == part.Name))
                    new Gta6Scene(project, assets).GoWith(camera, null, null);
                project.Remove(part);
                return new Gta6EditResult($"removed {part.Name}");
            case Gta6EditKind.Key:
                return part switch
                {
                    Gta6ScenePed ped => ApplyKey(project, ped, assets),
                    Gta6SceneCamera camera => ApplyKey(project, camera, assets),
                    _ => ApplyKey(project, (Gta6SceneObject)part, assets),
                };
            case Gta6EditKind.Spin:
                return ApplySpin(project, part, assets);
            case Gta6EditKind.Hold:
                return ApplyHold(project, part, assets);
            case Gta6EditKind.Release:
            {
                bool Within(int from, int to) => to >= (From ?? 0) && from <= (To ?? int.MaxValue);
                int released, looks = 0;
                if (part is Gta6ScenePed ped)
                {
                    var limbs = Bone == null ? WantedBones(part, assets) : [.. WantedBones(part, assets) ?? [], FindBone(part, Bone, assets)];
                    released = ped.Holds.RemoveAll(hold => (limbs == null || limbs.Contains(hold.Limb)) && Within(hold.From, hold.To));
                    if (limbs?.Contains(Gta6HeadLook.Head) != false)
                        looks = ped.Looks.RemoveAll(look => Within(look.From, look.To));
                }
                else
                    released = Bone == null && Bones == null ? ((Gta6SceneObject)part).Release(hold => Within(hold.From, hold.To))
                        : throw new ArgumentException($"{part.Name} is an object: from and to say which of its holds are meant.");
                return new Gta6EditResult($"released {released} hold(s){(looks == 0 ? "" : $" and {looks} look(s)")} of {part.Name}", part.Name);
            }
            case Gta6EditKind.Pose:
                return ApplyPose(project, PedOnly(part), assets);
            case Gta6EditKind.Shoot:
                return ApplyShoot(project, part, assets);
            case Gta6EditKind.Take:
                return ApplyTake(project, PedOnly(part), assets);
            case Gta6EditKind.Loop:
                return ApplyLoop(project, Who == null ? [.. project.Peds, .. project.Objects.Where(thing => thing.Acts)]
                    : [part is Gta6SceneCamera ? throw new ArgumentException($"{part.Name} is a camera: loop is for peds and objects.") : part], assets);
            case Gta6EditKind.Mirror:
                return ApplyMirror(project, PedOnly(part), assets);
            case Gta6EditKind.Look:
                return ApplyLook(project, PedOnly(part), assets);
            case Gta6EditKind.Copy:
            {
                int from = FrameOf(project, From, "from"), to = FrameOf(project, To, "to");
                var wanted = WantedBones(part, assets);
                var pose = part.CopyPose(from).Where(item => wanted == null || wanted.Contains(item.Key)).ToDictionary();
                part.PastePose(pose, to);
                return new Gta6EditResult($"copied the pose of {pose.Count} bone(s) from frame {from} to {to}", part.Name, null, to);
            }
        }
        var places = Places(part, assets);
        if (Op == Gta6EditKind.Delete)
        {
            if (Bones == null && From == null && To == null)
                throw new ArgumentException("Say which keys to delete: bones, from and to.");
            part.RemoveKeys(places);
            return new Gta6EditResult($"deleted {places.Length} key(s)", part.Name);
        }
        var moved = part.MoveKeys(places, By ?? throw new ArgumentException("Say how many frames to move the keys by."));
        return new Gta6EditResult($"moved {moved.Count} key(s)", part.Name, moved.Count > 0 ? moved[0].Bone : null, moved.Count > 0 ? Math.Min(moved[0].Frame, project.LastFrame) : null);
    }

    // Says so when something is given that only other parts have.
    void CheckOwn(Gta6ScenePart part)
    {
        if (part is not Gta6SceneCamera && (LookAt != null && Op != Gta6EditKind.Look || Fov != null))
            throw new ArgumentException($"{part.Name} is no camera: lookAt and fov are for cameras." + (part is Gta6ScenePed && LookAt != null ? " The op look has a ped look at something." : ""));
        if (part is not Gta6SceneCamera && Op == Gta6EditKind.Key && (At != null || Heading != null))
            throw new ArgumentException($"{part.Name} is no camera: place moves it and turn turns it, from where it rests.");
        if (part is not Gta6SceneCamera && Op == Gta6EditKind.Set && TurnBy != null)
            throw new ArgumentException($"{part.Name} is no camera: turnBy is for cameras and keys.");
    }

    static Gta6ScenePed PedOnly(Gta6ScenePart part) => part as Gta6ScenePed ?? throw new ArgumentException($"{part.Name} is no ped: say which one.");

    Gta6EditResult ApplySettings(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        var part = Who == null ? project.Peds[0] : project.Part(Who) ?? throw new ArgumentException($"The scene has no \"{Who}\".");
        if (Name != null && Who != null)
            project.Rename(part, Name);
        else if (Name != null)
            project.Name = Name.Trim() is { Length: > 0 } name ? name : throw new ArgumentException("The name is empty.");
        project.Author = Author == null ? project.Author : Author.Trim() is { Length: > 0 } author ? author : null;
        project.LastFrame = LastFrame ?? project.LastFrame;
        project.FramesPerSecond = Fps ?? project.FramesPerSecond;
        project.FootSteps = Footsteps ?? project.FootSteps;
        var play = project.Play;
        project.Play = (play with
        {
            Part = Part ?? play.Part, Loops = Loops ?? play.Loops, KeepsPose = KeepsPose ?? play.KeepsPose, StopsWhenMoving = StopsWhenMoving ?? play.StopsWhenMoving,
            Speed = Speed ?? play.Speed, BlendIn = BlendIn ?? play.BlendIn, BlendOut = BlendOut ?? play.BlendOut, Extra = Flags == null ? play.Extra : ReadFlags(Flags),
        }).Checked();
        string more = Arrange(project, part, assets);
        return new Gta6EditResult((Who == null ? "changed the settings" : $"changed {part.Name}") + more, Who == null ? null : part.Name);
    }

    static Gta6PlayFlags? ReadFlags(ulong[] flags) => flags is not { Length: 4 } || flags[3] > uint.MaxValue ? throw new ArgumentException("flags takes four numbers: play, task, limbs and physics.")
        : flags.All(field => field == 0) ? null : new Gta6PlayFlags(flags[0], flags[1], flags[2], (uint)flags[3]);

    Gta6EditResult ApplyLoop(Gta6AnimationProject project, IReadOnlyList<Gta6ScenePart> parts, Gta6SceneAssets assets)
    {
        const int Usual = 10;
        int last = project.LastFrame, frames = Frames ?? Math.Clamp(last / 3, 1, Usual);
        if (frames < 1 || frames > last)
            throw new ArgumentException($"It goes back to how it starts in 1 to {last} frames.");
        // A thing that has gone somewhere comes back when that one is asked to.
        var gone = Gta6Loop.Close(project, parts, frames, back: Who != null, assets);
        project.Play = project.Play with { Loops = true, KeepsPose = false };
        static string Names(IEnumerable<Gta6ScenePart> some) => string.Join(" and ", some.Select(part => part.Name));
        string elsewhere = gone.Length == 0 ? "" : $"; {Names(gone)} {(gone.Length == 1 ? "is" : "are")} somewhere else by then" +
            (Who == null && gone.Any(thing => thing.Holds.Count == 0) ? ": loop a thing alone to bring it back" : "");
        return new Gta6EditResult($"made {Names(parts)} end at frame {last} as at frame 0, to loop{elsewhere}", parts[0].Name, null, last);
    }

    Gta6EditResult ApplyAdd(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        if (What == Gta6SceneThing.Camera)
            return AddCamera(project, assets);
        if (What == Gta6SceneThing.Weapon && On != null)
            return AddHeld(project, assets);
        if (Frame != null)
            throw new ArgumentException("frame says from when on the scene is seen through a camera. For an effect it is from.");
        Gta6ScenePart part;
        if ((What ?? throw new ArgumentException("Say what to add: a ped, a box, a vehicle, a prop, a weapon, an effect or a camera.")) == Gta6SceneThing.Effect)
        {
            var (particles, own) = ReadEffect(assets);
            part = project.AddEffect(particles, own, Name);
            // Without a place, half a metre over the ground.
            if (On == null)
                part.At = Before(project, 1, assets).Position + new Vector3(0, 0, 0.5f);
        }
        else if (What == Gta6SceneThing.Ped)
        {
            if (Name != null)
                throw new ArgumentException("Peds have the names ped1 to ped4.");
            // Without a place, face to face with the first.
            var before = Before(project, 1, assets);
            part = project.AddPed(Ped == Gta6PlayerPed.Lucia);
            (part.At, part.Heading) = (before.Position, before.Heading + 180);
        }
        else
            part = project.AddObject(Enum.Parse<Gta6ObjectKind>(What.Value.ToString()), Model, Name);
        Arrange(project, part, assets);
        if (part is Gta6SceneObject thing && At == null)
        {
            var model = assets.Model(thing);
            var before = Before(project, 0.5f + Math.Max(-model.Low.Y, model.High.Y), assets);
            (thing.At, thing.Heading) = (before.Position, Heading ?? before.Heading);
        }
        return new Gta6EditResult($"added {part.Name}", part.Name);
    }

    // Where something new is put that is given no place: before the first ped, or before what that sits in, and headed as that is.
    static (Vector3 Position, float Heading) Before(Gta6AnimationProject project, float ahead, Gta6SceneAssets assets)
    {
        var first = project.Peds[0];
        var place = first.Standing;
        if (first.SeatOf is { } name && project.Object(name) is { } around)
        {
            place = new Gta6Scene(project, assets).Place(around, 0);
            place = place with { Position = place.Position with { Z = 0 } };
            ahead -= assets.Model(around).Low.Y;
        }
        float heading = Gta6MoverTravel.Heading(place.Turn) ?? 0;
        return (place.Position + Vector3.Transform(new Vector3(0, -ahead, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading)), heading * 180 / MathF.PI);
    }

    Gta6EditResult AddCamera(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        const float Away = 3, AwayFromSeat = 5.5f, Height = 1.5f;
        var camera = project.AddCamera(Name);
        // Without a place, before the first ped and a little to the side; it looks at that one, or at what it goes with, when nothing else is said.
        var (first, scene) = (project.Peds[0], new Gta6Scene(project, assets));
        var before = scene.Place(first, 0).Apply(Vector3.Normalize(new Vector3(0.4f, -1, 0)) * (first.SeatOf == null ? Away : AwayFromSeat));
        camera.At = before with { Z = Height };
        (LookAt == null && Turn == null && Heading == null ? this with { LookAt = string.IsNullOrWhiteSpace(On) ? first.Name : On } : this).Arrange(project, camera, assets);
        bool isOn = Frame != null || project.Cuts.Count == 0;
        if (isOn)
            project.Cut(Frame == null ? 0 : FrameOf(project, Frame, "frame"), camera);
        return new Gta6EditResult($"added {camera.Name}{(isOn ? $", which is on from frame {Frame ?? 0}" : "; cut to it for the scene to be seen through it")}", camera.Name, null, Frame);
    }

    Gta6EditResult ApplyCut(Gta6AnimationProject project)
    {
        int frame = FrameOf(project, Frame, "frame");
        string wanted = Who?.Trim() ?? throw new ArgumentException($"Say what the scene is seen through from there: a camera, {Gta6AnimationProject.PlayersCamera} for the player's own, or {Gta6AnimationProject.NoCut} for no cut.");
        if (wanted.Equals(Gta6AnimationProject.NoCut, StringComparison.OrdinalIgnoreCase))
            return project.RemoveCut(frame) ? new Gta6EditResult($"took the cut at frame {frame} away", Frame: frame)
                : throw new ArgumentException($"There is no cut at frame {frame}. " + (project.Cuts.Count == 0 ? "The scene has none." : $"The scene has cuts at {string.Join(", ", project.Cuts.Keys)}."));
        bool isPlayers = wanted.Equals(Gta6AnimationProject.PlayersCamera, StringComparison.OrdinalIgnoreCase);
        var camera = isPlayers ? null : project.Camera(wanted) ?? throw new ArgumentException($"The scene has no camera \"{wanted}\". " +
            (project.Cameras.Count == 0 ? "Add one first." : $"It has {string.Join(", ", project.Cameras.Select(other => other.Name))}."));
        project.Cut(frame, camera);
        return new Gta6EditResult($"{camera?.Name ?? "the player's own camera"} is on from frame {frame}", camera?.Name, null, frame);
    }

    // What add and set have in common: where a part is and what it is. Returns what else that changed, in words.
    string Arrange(Gta6AnimationProject project, Gta6ScenePart part, Gta6SceneAssets assets)
    {
        part.At = At == null ? part.At : ReadVector(At, "at");
        part.Heading = Heading is not { } heading ? part.Heading : float.IsFinite(heading) ? heading : throw new ArgumentException("heading is a number of degrees.");
        if (part is not Gta6SceneEffect && new object?[] { Effect, Scale, From, To }.Any(given => given != null))
            throw new ArgumentException($"{part.Name} is no effect: effect, scale, from and to are for effects.");
        if (part is not Gta6TurnedPart && (On != null || Spot != null))
            throw new ArgumentException($"{part.Name} is no effect or camera, which go with what they are on: hold it there.");
        if (part is not Gta6TurnedPart && Turn != null)
            throw new ArgumentException($"{part.Name} faces its heading: turn is for effects, cameras and keys.");
        if (EngineOn != null && part is not Gta6SceneObject { Kind: Gta6ObjectKind.Vehicle })
            throw new ArgumentException($"{part.Name} is no vehicle: only one of those has an engine.");
        if (part is not Gta6SceneObject && (Model != null || Size != null || InWorld != null))
            throw new ArgumentException($"{part.Name} is no object: model, size and inWorld are for vehicles, props and boxes." +
                part switch { Gta6ScenePed => " ped chooses jason or lucia.", Gta6SceneEffect => " scale makes an effect larger.", _ => "" });
        CheckOwn(part);
        if (part is Gta6ScenePed ped)
        {
            if (Ped is { } wanted)
            {
                // Her hands are smaller than his.
                var regrip = new Gta6Scene(project, assets).KeepGrips();
                ped.Female = wanted == Gta6PlayerPed.Lucia;
                regrip();
            }
            ped.Climbs = Climbs ?? ped.Climbs;
            if (Seat != null)
                TakeSeat(project, ped, assets);
            return "";
        }
        if (Ped != null || Seat != null || Climbs != null)
            throw new ArgumentException($"{part.Name} is no ped: ped, seat and climbs are for peds.");
        if (part is Gta6SceneEffect effect)
        {
            ArrangeEffect(project, effect, assets);
            return "";
        }
        if (part is Gta6SceneCamera camera)
        {
            ArrangeCamera(project, camera, assets);
            return "";
        }
        var thing = (Gta6SceneObject)part;
        if (Size != null)
        {
            var size = ReadVector(Size, "size");
            thing.Size = thing.Kind != Gta6ObjectKind.Box ? throw new ArgumentException("Only a box has a size.")
                : size is { X: > 0 and <= 100, Y: > 0 and <= 100, Z: > 0 and <= 100 } ? size : throw new ArgumentException("A box is up to 100 m wide, deep and high.");
        }
        string more = Model == null ? "" : ChangeModel(project, thing, thing.Kind == Gta6ObjectKind.Weapon ? Gta6SceneWeapons.FullName(Model) : Model.Trim().ToLowerInvariant(), assets);
        thing.InWorld = InWorld switch
        {
            true when thing.Kind == Gta6ObjectKind.Weapon => throw new ArgumentException("The scene brings its weapons itself: inWorld is for vehicles and props."),
            true when thing.Kind == Gta6ObjectKind.Box => throw new ArgumentException("A box stands for something of the world already: inWorld is for vehicles and props."),
            { } wanted => wanted,
            null => thing.InWorld,
        };
        thing.EngineOn = EngineOn ?? thing.EngineOn;
        // Says so when the game has no such model. Keys for parts it doesn't have are of no use.
        var parts = assets.Bones(thing);
        thing.RemoveKeys([.. thing.Keys.Where(track => !parts.Contains(track.Key)).SelectMany(track => track.Value.Keys.Select(frame => new Gta6KeyPlace(track.Key, frame)))]);
        return more;
    }

    // Has an object be another of the game's models. Who sat in a seat that this one lacks takes another, and what was on any other spot it lacks stays
    // where it was, on the whole of it.
    static string ChangeModel(Gta6AnimationProject project, Gta6SceneObject thing, string wanted, Gta6SceneAssets assets)
    {
        if (thing.Kind == Gta6ObjectKind.Box)
            throw new ArgumentException("A box has no model.");
        if (thing.Model == wanted)
            return "";
        var scene = new Gta6Scene(project, assets);
        var old = assets.Model(thing).Spots;
        // Says so when the game has no such model.
        var model = assets.Model(new Gta6SceneObject { Name = thing.Name, Kind = thing.Kind, Model = wanted });
        bool Lacks(string? on, string? spot) => on == thing.Name && spot != null && !model.Spots.ContainsKey(spot);
        string[] lost = [.. project.Peds.SelectMany(ped => ped.Holds).Select(hold => (hold.On, hold.Spot)).Concat(project.Objects.SelectMany(other => other.Holds).Select(hold => (hold.On, hold.Spot)))
            .Concat(project.Parts.OfType<Gta6TurnedPart>().Select(part => (part.On, part.Spot))).Concat(project.Peds.SelectMany(ped => ped.Looks).Select(look => (look.On, look.Spot)))
            .Where(place => Lacks(place.On, place.Spot)).Select(place => place.Spot!).Distinct().Order(StringComparer.Ordinal)];
        Gta6Placement Was(string spot, Vector3 point, Quaternion turn) => old.GetValueOrDefault(spot, Gta6Placement.None).Apply(new Gta6Placement(point, turn));

        foreach (var camera in project.Cameras.Where(camera => Lacks(camera.On, camera.Spot)))
            scene.GoWith(camera, thing.Name, null);
        // What a hand has by its grip, it goes on to have by that of the new model.
        var regrip = scene.KeepGrips();
        thing.Model = wanted;
        regrip();
        foreach (var ped in project.Peds)
        {
            for (int i = 0; i < ped.Holds.Count; i++)
                if (ped.Holds[i] is var hold && Lacks(hold.On, hold.Spot) && Was(hold.Spot!, hold.Point, hold.Turn ?? Quaternion.Identity) is var place)
                    ped.Holds[i] = hold with { Spot = null, Point = place.Position, Turn = hold.Turn == null ? null : place.Turn };
            for (int i = 0; i < ped.Looks.Count; i++)
                if (Lacks(ped.Looks[i].On, ped.Looks[i].Spot))
                    ped.Looks[i] = ped.Looks[i] with { Spot = null };
        }
        foreach (var other in project.Objects)
            other.ChangeHolds(hold => Lacks(hold.On, hold.Spot) && Was(hold.Spot!, hold.Point, hold.Turn) is var place ? hold with { Spot = null, Point = place.Position, Turn = place.Turn } : hold);
        foreach (var effect in project.Effects.Where(effect => Lacks(effect.On, effect.Spot)))
        {
            var place = Was(effect.Spot!, effect.Placed.Position, effect.Placed.Turn);
            (effect.Spot, effect.At, effect.Heading, effect.Turn) = (null, place.Position, 0, place.Turn);
        }
        return (lost.Length == 0 ? "" : $"; it has no {string.Join(", ", lost)}, and what was there is on the whole of it now") + ChangeSeats(project, thing, model);
    }

    // Seats those anew who sat where a vehicle has no seat now: who drove before the others.
    static string ChangeSeats(Gta6AnimationProject project, Gta6SceneObject thing, Gta6SceneModel model)
    {
        string more = "";
        string? driver = Gta6SeatControls.Driver(model);
        foreach (var ped in project.Peds.Where(ped => ped.SeatOf == thing.Name && !model.Seats.Contains(ped.Seat!)).OrderBy(ped => !Gta6SeatControls.IsDriver(ped.Seat!)).ToArray())
        {
            bool drove = Gta6SeatControls.IsDriver(ped.Seat!);
            var taken = project.Peds.Where(other => other != ped && other.SeatOf == thing.Name).Select(other => other.Seat).ToHashSet();
            ped.Seat = model.Seats.Where(seat => !taken.Contains(seat)).OrderBy(seat => (seat == driver) != drove).FirstOrDefault();
            ped.SeatOf = ped.Seat == null ? null : thing.Name;
            more += $"; {ped.Name} {(ped.Seat == null ? "has no seat in it and stands" : $"sits in {ped.Seat} now")}";
        }
        return more;
    }

    void ArrangeCamera(Gta6AnimationProject project, Gta6SceneCamera camera, Gta6SceneAssets assets)
    {
        if (Fov is { } degrees)
            camera.FieldOfView = camera.Keys.ContainsKey(Gta6SceneCamera.Zoom) ? throw new ArgumentException($"{camera.Name} zooms by its keys: key fov at their frames.")
                : Gta6SceneCamera.Checked(degrees);
        if (On != null || Spot != null)
        {
            GoWith(project, camera, assets);
            // The place that is given is from there.
            camera.At = At == null ? camera.At : ReadVector(At, "at");
        }
        if (LookAt == null && Turn == null && TurnBy == null && Heading == null)
            return;
        // Keys that move it are moved with it, but the ways they look don't all become one.
        if (camera.Keys.ContainsKey(camera.MovingBone))
            throw new ArgumentException($"{camera.Name} is moved by its keys: key lookAt or turn at their frames.");
        camera.Stand(Seeing(project, camera, 0, assets));
    }

    void GoWith(Gta6AnimationProject project, Gta6SceneCamera camera, Gta6SceneAssets assets)
    {
        var scene = new Gta6Scene(project, assets);
        string? name = On ?? camera.On;
        if (string.IsNullOrWhiteSpace(name))
        {
            scene.GoWith(camera, null, Spot == null ? null : throw new ArgumentException("Say on what the spot is."));
            return;
        }
        var on = project.Part(name) ?? throw new ArgumentException($"The scene has no \"{name}\" to go with.");
        if (on is Gta6TurnedPart)
            throw new ArgumentException($"{on.Name} is {(on is Gta6SceneCamera ? "a camera" : "an effect")}: a camera goes with a ped or an object.");
        string? spot = string.IsNullOrWhiteSpace(Spot) ? null : SpotNamed(on, Spot, assets);
        // Says so when there is no such spot.
        scene.Spot(on.Name, spot, 0);
        scene.GoWith(camera, on.Name, spot);
    }

    // Where a camera is to be and look at a frame, from what it goes with, as far as that is said, and else as it is.
    Gta6Placement Seeing(Gta6AnimationProject project, Gta6SceneCamera camera, int frame, Gta6SceneAssets assets)
    {
        if (new object?[] { LookAt, Turn, TurnBy, Heading }.Count(given => given != null) > 1)
            throw new ArgumentException("Give one of lookAt, turn, turnBy and heading.");
        var place = camera.View(frame).Place;
        if (At != null)
            place = place with { Position = ReadVector(At, "at") + Gta6Scene.OnGround };
        if (Turn != null)
            return place with { Turn = Gta6CameraView.FromAngles(ReadVector(Turn, "turn")) };
        if (TurnBy != null)
            return place with { Turn = Quaternion.Normalize(place.Turn * Gta6CameraView.FromAngles(ReadVector(TurnBy, "turnBy"))) };
        if (Heading is { } heading)
            return place with { Turn = Gta6CameraView.FromAngles(Gta6CameraView.ToAngles(place.Turn) with { Z = heading }) };
        if (LookAt == null)
            return place;
        var scene = new Gta6Scene(project, assets);
        var carrier = scene.Carrier(camera, frame);
        var at = carrier.Apply(place);
        return carrier.Undo(at with { Turn = Gta6CameraView.Towards(at.Position, ReadPoint(LookAt), at.Turn) });

        Vector3 ReadPoint(string text)
        {
            if (text.Contains(','))
                return ReadThree(text, "lookAt") + Gta6Scene.OnGround;
            var (part, spot) = FindSpot(project, text, assets);
            return part == camera ? throw new ArgumentException($"{camera.Name} can't look at itself.") : scene.Middle(part, spot, frame);
        }
    }

    void ArrangeEffect(Gta6AnimationProject project, Gta6SceneEffect effect, Gta6SceneAssets assets)
    {
        if (Op == Gta6EditKind.Set && Effect != null)
        {
            var (particles, own) = ReadEffect(assets);
            project.SetParticles(effect, particles, own, assets);
        }
        effect.Scale = Scale is not { } scale ? effect.Scale : scale is >= Gta6SceneEffect.LeastScale and <= Gta6SceneEffect.MostScale ? scale
            : throw new ArgumentException($"An effect's scale is {Gta6SceneEffect.LeastScale:0.##} to {Gta6SceneEffect.MostScale:0}.");
        effect.Turn = Turn == null ? effect.Turn : Gta6AnimationProject.FromAngles(ReadVector(Turn, "turn"));
        effect.From = From == null ? effect.From : FrameOf(project, From, "from");
        effect.To = To == null ? effect.To : To < 0 ? null : FrameOf(project, To, "to");
        if (effect.To != null && !assets.Made(effect).Effect.Loops)
            throw new ArgumentException($"{effect.Name} ends by itself, and the game can't stop it before: leave out its last frame.");
        if (effect.To < effect.From)
            throw new ArgumentException($"{effect.Name} ends at frame {effect.To}, before it starts.");
        if (On == null && Spot == null)
            return;
        var scene = new Gta6Scene(project, assets);
        string? name = On ?? effect.On;
        if (string.IsNullOrWhiteSpace(name))
        {
            if (Spot != null)
                throw new ArgumentException("Say on what the spot is.");
            // It stays where it was when nothing else is said.
            if (effect.On != null && At == null)
                effect.At = scene.Place(effect, effect.From).Position - Gta6Scene.OnGround;
            effect.On = effect.Spot = null;
            return;
        }
        var on = project.Part(name) ?? throw new ArgumentException($"The scene has no \"{name}\" to play on.");
        bool whole = string.IsNullOrWhiteSpace(Spot);
        string? spot = !whole ? SpotNamed(on, Spot!, assets) : on is Gta6ScenePed ? RightHand : null;
        if (!on.CarriesEffects)
            throw new ArgumentException($"{on.Name} is {(on is Gta6SceneObject ? "a box, which isn't there in the game" : on is Gta6SceneCamera ? "a camera" : "an effect itself")}: put the effect at a place, or on a ped, vehicle or prop.");
        // Says so when there is no such spot.
        scene.Spot(on.Name, spot, effect.From);
        if (At == null && (on.Name, spot) != (effect.On, effect.Spot))
            effect.At = Vector3.Zero;
        (effect.On, effect.Spot) = (on.Name, spot);
    }

    // The effect meant: one of the game's, or that of a Particle Builder file with its changes.
    (Gta6ParticleProject Particles, bool Own) ReadEffect(Gta6SceneAssets assets)
    {
        string wanted = Effect?.Trim() ?? throw new ArgumentException("Say which effect: dictionary/effect, or a Particle Builder file.");
        bool own = wanted.EndsWith(Gta6ParticleProject.Extension, StringComparison.OrdinalIgnoreCase);
        Gta6ParticleProject particles;
        if (own)
            particles = Gta6ParticleProject.Load(File.Exists(wanted) ? File.ReadAllText(wanted) : throw new ArgumentException($"There is no file {wanted}."));
        else if (wanted.Split('/', ' ') is [{ Length: > 0 } dictionary, { Length: > 0 } name])
            particles = new Gta6ParticleProject { Dictionary = dictionary, Effect = name };
        else
            throw new ArgumentException($"\"{wanted}\" is no effect: write dictionary/effect, as particle-list has them, or the name of a Particle Builder file (*{Gta6ParticleProject.Extension}).");
        var effects = assets.EffectsOf(particles.Dictionary);
        particles = particles with { Dictionary = effects.Name, Effect = Gta6ParticleEdit.FindEffect(effects, particles.Effect).Name };
        // Says so when a layer that is changed isn't there.
        Gta6ParticleAddon.Parts(effects, particles.Effect, particles.Changes);
        return (particles, own);
    }

    void TakeSeat(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        if (string.IsNullOrWhiteSpace(Seat))
        {
            ped.SeatOf = ped.Seat = null;
            return;
        }
        var parts = Seat.Split('/', 2);
        var thing = project.Object(parts[0].Trim()) ?? throw new ArgumentException($"The scene has no object \"{parts[0]}\" to sit in: add the vehicle first.");
        var seats = assets.Model(thing).Seats.ToArray();
        string? seat = parts.Length > 1 ? seats.FirstOrDefault(name => name.Equals(parts[1].Trim(), StringComparison.OrdinalIgnoreCase))
            : seats.OrderBy(name => !Gta6SeatControls.IsDriver(name)).FirstOrDefault();
        ped.Seat = seat ?? throw new ArgumentException(seats.Length == 0 ? $"{thing.Name} has no seats." : $"{thing.Name} has the seats {string.Join(", ", seats)}.");
        ped.SeatOf = thing.Name;
        new Gta6Scene(project, assets).Check();
    }

    Gta6EditResult ApplyKey(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        if (new object?[] { Turn, TurnBy, Aim, Reach }.Count(given => given != null) > 1)
            throw new ArgumentException("Give one of turn, turnBy, aim and reach.");
        string bone = FindBone(assets.Skeleton(ped.Female), Bone ?? throw new ArgumentException("Say which bone to key."));
        int frame = FrameOf(project, Frame, "frame");
        if (Gta6HandPose.HandOf(bone) is { } hand)
            CheckFingersFree(project, ped, hand, frame, assets);
        if (Reach != null)
        {
            if (Place != null)
                throw new ArgumentException("reach is for hands and feet, place for ROOT.");
            string limb = Limb(bone);
            if (ped.Holds.Find(hold => hold.Limb == limb && hold.From <= frame && frame <= hold.To) is { } held)
                throw new ArgumentException($"{ped.Name}'s {ShortName(limb)} holds on{(held.On == null ? "" : $" {held.On}")} from frame {held.From} to {held.To}, whatever its keys say: release it there, or hold it elsewhere.");
            new Gta6Scene(project, assets).Reach(ped, limb, frame, ReadVector(Reach, "reach"), Ease);
            return new Gta6EditResult($"brought {ped.Name}'s {ShortName(bone)} there at frame {frame}", ped.Name, bone, frame);
        }
        var key = assets.Sample(ped, bone, frame);
        if (Turn != null)
            key = key with { Rotation = Gta6AnimationProject.FromAngles(ReadVector(Turn, "turn")) };
        else if (TurnBy != null)
            key = key with { Rotation = key.Rotation * Gta6AnimationProject.FromAngles(ReadVector(TurnBy, "turnBy")) };
        else if (Aim != null)
            key = key with { Rotation = new Gta6Scene(project, assets).Aim(ped, bone, frame, ReadDirection(Aim)) };
        if (Place != null)
            key = key with { Offset = bone == Gta6ScenePed.RootBone ? ReadVector(Place, "place") : throw new ArgumentException("Only ROOT can be moved: other bones turn, and hands and feet reach.") };
        ped.SetKey(new Gta6KeyPlace(bone, frame), key with { Ease = Ease ?? key.Ease });
        return new Gta6EditResult($"posed {ped.Name}'s {ShortName(bone)} at frame {frame}", ped.Name, bone, frame);
    }

    Gta6EditResult ApplyKey(Gta6AnimationProject project, Gta6SceneObject thing, Gta6SceneAssets assets)
    {
        if (Aim != null || Reach != null)
            throw new ArgumentException($"{thing.Name} is an object: key it and its parts with place, turn or turnBy.");
        if (Turn != null && TurnBy != null)
            throw new ArgumentException("Give one of turn and turnBy.");
        string bone = FindBone(thing, Bone, assets);
        int frame = FrameOf(project, Frame, "frame");
        if (bone == Gta6SceneObject.Shot)
            throw new ArgumentException($"{thing.Name}'s shots are made with shoot.");
        if (bone == Gta6SceneObject.Track)
        {
            CheckFree(thing, frame);
            // One that was let go before is moved from where that was.
            thing.KeyPlace(frame, Keyed(thing, bone, frame, thing.LetGoBefore(frame) is { } last ? thing.Sample(bone, last.To) : Gta6PoseKey.Rest));
            return new Gta6EditResult($"moved {thing.Name} at frame {frame}", thing.Name, bone, frame);
        }
        thing.SetKey(new Gta6KeyPlace(bone, frame), Keyed(thing, bone, frame, Gta6PoseKey.Rest));
        return new Gta6EditResult($"posed {thing.Name}'s {bone} at frame {frame}", thing.Name, bone, frame);
    }

    Gta6EditResult ApplyKey(Gta6AnimationProject project, Gta6SceneCamera camera, Gta6SceneAssets assets)
    {
        if (Place != null || Aim != null || Reach != null)
            throw new ArgumentException($"{camera.Name} is a camera: at says where it is, lookAt, turn or turnBy where it looks, and fov how much it sees.");
        int frame = FrameOf(project, Frame, "frame");
        string? bone = Bone == null ? null : FindBone(camera, Bone, assets);
        bool moves = At != null || LookAt != null || Turn != null || TurnBy != null || Heading != null, zooms = Fov != null;
        // Without anything to change it is keyed as it is.
        if (!moves && !zooms)
            (moves, zooms) = (bone != Gta6SceneCamera.Zoom, bone != camera.MovingBone);
        if (moves)
            camera.KeyPlace(frame, Seeing(project, camera, frame, assets), Ease);
        if (zooms)
            camera.KeyFieldOfView(frame, Fov ?? camera.View(frame).FieldOfView, Ease);
        return new Gta6EditResult($"{(moves ? "placed" : "zoomed")} {camera.Name} at frame {frame}", camera.Name, moves ? camera.MovingBone : Gta6SceneCamera.Zoom, frame);
    }

    Gta6PoseKey Keyed(Gta6SceneObject thing, string bone, int frame, Gta6PoseKey start)
    {
        var key = thing.Sample(bone, frame);
        return new Gta6PoseKey(Turn != null ? start.Rotation * Gta6AnimationProject.FromAngles(ReadVector(Turn, "turn"))
            : TurnBy != null ? key.Rotation * Gta6AnimationProject.FromAngles(ReadVector(TurnBy, "turnBy")) : key.Rotation,
            Place != null ? start.Offset + ReadVector(Place, "place") : key.Offset, Ease ?? key.Ease);
    }

    // Says so when an object can't be moved at a frame, because something has it or it falls.
    static void CheckFree(Gta6SceneObject thing, int frame)
    {
        if (thing.HoldAt(frame) is { } held)
            throw new ArgumentException($"{thing.Name} is held {(held.On == null ? "at a place" : $"by {held.On}")} from frame {held.From} to {held.To}: hold it otherwise there, or key it before or after.");
        if (thing.LetGoBefore(frame) is { Falls: true } last)
            throw new ArgumentException($"{thing.Name} falls when it is let go at frame {last.To}: hold it without falls to move it from there.");
    }

    Gta6EditResult ApplySpin(Gta6AnimationProject project, Gta6ScenePart part, Gta6SceneAssets assets)
    {
        // From a key to the next a bone goes the short way round, and faster than this it isn't seen which way it goes.
        const float MostBetweenKeys = 90, MostPerFrame = 120;
        string bone = FindBone(part, Bone, assets);
        if (part is Gta6SceneCamera && bone != part.MovingBone)
            throw new ArgumentException($"{part.Name}'s field of view can't turn: key fov.");
        if (bone == Gta6SceneObject.Shot)
            throw new ArgumentException($"{part.Name}'s shots can't turn.");
        int from = FrameOf(project, From ?? 0, "from"), to = FrameOf(project, To ?? project.LastFrame, "to"), frames = to - from;
        if (frames < 1)
            throw new ArgumentException("A turn ends after it starts.");
        if (part is Gta6SceneObject thing && bone == Gta6SceneObject.Track)
        {
            CheckFree(thing, from);
            CheckFree(thing, to);
        }
        float degrees = (Turns ?? 1) * 360;
        if (!float.IsFinite(degrees) || degrees == 0 || MathF.Abs(degrees) > MostPerFrame * frames)
            throw new ArgumentException($"In {frames} frames it can make up to {MostPerFrame * frames / 360:0.#} turns.");
        var start = assets.Sample(part, bone, from);
        var axis = Axis?.Trim().ToLowerInvariant() switch
        {
            "x" => Vector3.UnitX, "y" => Vector3.UnitY, "z" => Vector3.UnitZ,
            null => throw new ArgumentException("Say what to turn about: x, y or z of its own, or up, down, left, right, forward, back, or x,y,z."),
            _ => Vector3.Transform(ReadDirection(Axis), Quaternion.Conjugate(new Gta6Scene(project, assets).Axes(part, bone, from))),
        };
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Abs(degrees) / MostBetweenKeys), 1, frames);
        // It turns while it goes where its keys took it.
        var keys = Enumerable.Range(0, steps + 1).Select(step => from + (int)MathF.Round((float)step * frames / steps)).Select(frame => (Frame: frame, Key: assets.Sample(part, bone, frame) with
        {
            Rotation = start.Rotation * Quaternion.CreateFromAxisAngle(axis, degrees * (frame - from) / frames * MathF.PI / 180), Ease = frame < to ? Gta6KeyEase.Flow : assets.Sample(part, bone, to).Ease,
        })).ToArray();
        part.RemoveKeys(Enumerable.Range(from, frames + 1).Select(frame => new Gta6KeyPlace(bone, frame)));
        foreach (var (frame, key) in keys)
            part.SetKey(new Gta6KeyPlace(bone, frame), key);
        return new Gta6EditResult($"turned {part.Name}{(bone == part.MovingBone ? "" : $"'s {ShortName(bone)}")} {MathF.Abs(degrees) / 360:0.##} times from frame {from} to {to}", part.Name, bone, from);
    }

    /// <summary>The bone of a ped, the part of an object or what a camera has keys for (<see cref="Gta6SceneCamera.Tracks"/>) meant by a name; the object's or camera's place when none is given.</summary>
    public static string FindBone(Gta6ScenePart part, string? name, Gta6SceneAssets assets)
    {
        if (part is Gta6ScenePed ped)
            return FindBone(assets.Skeleton(ped.Female), name ?? throw new ArgumentException("Say which bone, such as ROOT for the whole ped."));
        if (part is Gta6SceneCamera)
            return Gta6SceneCamera.Tracks.FirstOrDefault(track => IsNamed(track, name ?? Gta6SceneObject.Track))
                ?? throw new ArgumentException($"{part.Name} is a camera: {Gta6SceneObject.Track} is where it is and looks, {Gta6SceneCamera.Zoom} how much it sees.");
        var thing = (Gta6SceneObject)part;
        if (name == null || name.Equals(Gta6SceneObject.Track, StringComparison.OrdinalIgnoreCase))
            return Gta6SceneObject.Track;
        if (name.Equals(Gta6SceneObject.Shot, StringComparison.OrdinalIgnoreCase) && assets.Bones(thing).Contains(Gta6SceneObject.Shot))
            return Gta6SceneObject.Shot;
        var parts = assets.Model(thing).Parts;
        const int MostNamed = 12;
        return parts.Find(name)?.Bone ?? throw new ArgumentException($"{thing.Name} has no part \"{name}\". " + (parts.All.Count == 0 ? "It is in one piece: only the whole of it can be moved."
            : $"What moves by itself is {string.Join(", ", parts.All.Take(MostNamed).Select(moving => moving.Bone))}{(parts.All.Count > MostNamed ? " and more, which anim-spots lists" : "")}."));
    }

    Gta6EditResult ApplyHold(Gta6AnimationProject project, Gta6ScenePart part, Gta6SceneAssets assets)
    {
        string? limb = part is not Gta6ScenePed holding ? null
            : Limb(FindBone(assets.Skeleton(holding.Female), Bone ?? throw new ArgumentException("Say which hand or foot to hold.")));
        int from = FrameOf(project, From, "from"), to = FrameOf(project, To ?? project.LastFrame, "to");
        if (to < from)
            throw new ArgumentException("A hold ends after it starts.");
        var on = On == null ? null : project.Part(On) is { } found and not Gta6TurnedPart ? found : throw new ArgumentException($"The scene has no \"{On}\" to hold on.");
        if (on == part)
            throw new ArgumentException($"{part.Name} can't hold on itself.");
        if (Spot != null && on == null)
            throw new ArgumentException("Say on what the spot is.");
        string? spot = Spot != null ? SpotNamed(on!, Spot, assets) : on is Gta6ScenePed && limb == null ? RightHand : null;
        var scene = new Gta6Scene(project, assets);
        // Says so when there is no such spot.
        scene.Spot(on?.Name, spot, from);
        if (part is Gta6SceneObject thing)
            return HoldObject(thing, scene, on?.Name, spot, from, to);
        var ped = (Gta6ScenePed)part;
        if (Turn != null || Keep != null || Thrown != null || Falls != null)
            throw new ArgumentException("turn, keep, thrown and falls are for holding an object.");
        var hold = Point == null && scene.HoldSecond(ped, limb!, from, to, on, spot) is { } second ? second : Point == null && Spot == null ? scene.HoldHere(ped, limb!, from, to, on?.Name, null)
            : new Gta6LimbHold(limb!, from, to, on?.Name, spot, Point == null ? Vector3.Zero : ReadVector(Point, "point"));
        ped.Hold(hold with { HandPose = HoldingPose(hold) });
        return new Gta6EditResult($"{ped.Name}'s {ShortName(limb!)} holds on{(on == null ? "" : $" {on.Name}")} from frame {from} to {to}", ped.Name, limb, from);
    }

    const string RightHand = "SKEL_R_Hand";

    // The bone of a ped or the spot of an object that a name means.
    static string SpotNamed(Gta6ScenePart on, string name, Gta6SceneAssets assets) => on is Gta6ScenePed ped ? FindBone(assets.Skeleton(ped.Female), name) : name.Trim().ToLowerInvariant();

    /// <summary>A part of the scene, or a bone or spot of it, as people write it: <c>ped2</c>, <c>ped2/R_Hand</c> or <c>car/steeringwheel</c>.</summary>
    public static (Gta6ScenePart Part, string? Spot) FindSpot(Gta6AnimationProject project, string text, Gta6SceneAssets assets)
    {
        string[] words = text.Split('/', 2);
        var part = project.Part(words[0].Trim()) ?? throw new ArgumentException($"The scene has no \"{words[0].Trim()}\" to look at. It has {string.Join(", ", project.Parts.Select(other => other.Name))}.");
        return (part, words.Length == 1 ? null : part is Gta6TurnedPart ? throw new ArgumentException($"{part.Name} has no spots.") : SpotNamed(part, words[1], assets));
    }

    Gta6EditResult HoldObject(Gta6SceneObject thing, Gta6Scene scene, string? on, string? spot, int from, int to)
    {
        if (Bone != null)
            throw new ArgumentException($"{thing.Name} is an object: on and spot say what holds it.");
        if (Keep == true && (Point != null || Turn != null))
            throw new ArgumentException("Give keep, or point and turn.");
        if (Thrown == true && thing.LetGoBefore(from) == null)
            throw new ArgumentException($"Nobody can have thrown {thing.Name}: first give it a hold that ends before frame {from}.");
        var hold = Keep == true || Point == null && Turn == null && spot == null ? scene.HoldHere(thing, from, to, on, spot) : null;
        if (hold == null)
        {
            var grip = scene.Grip(thing, on, spot);
            hold = new Gta6ObjectHold(from, to, on, spot, Point == null ? grip.Position : ReadVector(Point, "point"),
                Turn == null ? grip.Turn : Quaternion.Normalize(grip.Turn * Gta6AnimationProject.FromAngles(ReadVector(Turn, "turn"))));
        }
        thing.Hold(hold with { Thrown = Thrown == true, Falls = Falls == true, HandPose = HoldingPose(hold) });
        scene.Check();
        return new Gta6EditResult($"{thing.Name} is {(on == null ? "held at a place" : spot == null ? $"held on {on}" : $"on {on}'s {ShortName(spot)}")} from frame {from} to {to}", thing.Name, Gta6SceneObject.Track, from);
    }

    Gta6EditResult ApplyTake(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        if (assets.Clips == null)
            throw new ArgumentException("There are no clips to take from here.");
        Gta6Clip Chosen(Gta6ScenePed by, string? name) => Gta6ClipLibrary.Choose(assets.Clips(Clips ?? throw new ArgumentException("Say which clip dictionary to take from."), by.Female), name);
        var clip = Chosen(ped, Clip);
        int at = Frame ?? 0;
        if (at < 0)
            throw new ArgumentException("A clip starts at frame 0 or later.");
        // An animation in which nothing happens yet becomes as fast and as long as the clip, unless somebody has chosen otherwise. For one pose it stays as it is.
        bool empty = project.IsEmpty;
        if (empty && (From == null || From != To) && project.FramesPerSecond == Gta6AnimationProject.UsualFramesPerSecond && clip.FramesPerSecond is >= 10 and <= 120)
            project.FramesPerSecond = clip.FramesPerSecond;
        if (Cycle == true)
            return TakeCycle(project, ped, clip, at, assets);
        var poses = PosesOf(clip, project, ped, at, assets);
        var start = poses.StartOf(ped, at);
        var begins = (ped.SeatOf == null ? ped.Standing : new Gta6Scene(project, assets).Place(ped, at)).Apply(start);
        int made = TakeOnto(ped, poses, at, start, assets), end = at + poses.Frames - 1;
        var others = With ?? [];
        for (int i = 0; i < others.Length; i++)
        {
            int next = project.Peds.ToList().IndexOf(ped) + 1 + i;
            var other = next < project.Peds.Count ? project.Peds[next] : project.AddPed(others[i].Contains("lucia", StringComparison.OrdinalIgnoreCase));
            var otherPoses = PosesOf(Chosen(other, others[i]), project, other, at, assets);
            var otherStart = otherPoses.StartOf(other, at);
            if (other.SeatOf == null)
            {
                // The clips of a pair have both in one space. One that has moved before comes there from where that took it.
                var place = begins.Apply(poses.Stands.Undo(otherPoses.Stands));
                if (other.MovesBefore(at))
                    otherStart = other.Standing.Undo(place);
                else
                    (other.At, other.Heading) = (place.Position, (Gta6MoverTravel.Heading(place.Turn) ?? 0) * 180 / MathF.PI);
            }
            made += TakeOnto(other, otherPoses, at, otherStart, assets);
            end = Math.Max(end, at + otherPoses.Frames - 1);
        }
        bool chosen = !empty || poses.Frames == 1 || project.LastFrame != Gta6AnimationProject.UsualLastFrame;
        project.LastFrame = Math.Max(Math.Max(1, end), chosen ? project.LastFrame : 0);
        string seat = poses.IsSeated && ped.SeatOf == null ? $"; it is made for a seat, and {ped.Name} has none" : "";
        return new Gta6EditResult(poses.Frames == 1 ? $"took a pose of {clip.Name} at frame {at}{seat}" : $"took {clip.Name} from frame {at} to {end} ({made} keys){seat}", ped.Name, null, at);
    }

    Gta6EditResult TakeCycle(Gta6AnimationProject project, Gta6ScenePed ped, Gta6Clip clip, int at, Gta6SceneAssets assets)
    {
        if (at > 0 || With != null)
            throw new ArgumentException("One round of a movement is taken for one ped, from frame 0 on.");
        int start = From ?? 0;
        int round = (clip.FrameCount > 1 ? Gta6ClipPoses.Read(clip, assets.Skeleton(ped.Female), clip.FramesPerSecond, start, To).Cycle() : null) ?? throw new ArgumentException($"{clip.Name} doesn't come back to the pose it has at frame {start}.");
        var result = (this with { Cycle = null, From = start, To = start + round }).ApplyTake(project, ped, assets);
        int frames = (int)MathF.Round(round / clip.FramesPerSecond * project.FramesPerSecond);
        project.LastFrame = frames;
        // What is off after a round goes away over its last few frames.
        new Gta6AnimationEdit { Op = Gta6EditKind.Loop, Who = ped.Name, Frames = Math.Max(1, frames / 6) }.Apply(project, assets);
        return result with { Text = $"took one round of {clip.Name}, frames 0 to {frames}, to loop" };
    }

    Gta6ClipPoses PosesOf(Gta6Clip clip, Gta6AnimationProject project, Gta6ScenePed ped, int at, Gta6SceneAssets assets)
    {
        var poses = Gta6ClipPoses.Read(clip, assets.Skeleton(ped.Female), project.FramesPerSecond, From, To);
        return at + poses.Frames <= Gta6AnimationProject.MostFrames ? poses
            : throw new ArgumentException($"{clip.Name} would end at frame {at + poses.Frames - 1}: an animation has {Gta6AnimationProject.MostFrames} frames at most.");
    }

    // The number of keys made.
    int TakeOnto(Gta6ScenePed ped, Gta6ClipPoses poses, int at, Gta6Placement start, Gta6SceneAssets assets)
    {
        float accuracy = Accuracy is not { } centimetres ? Gta6ClipPoses.Accuracy
            : centimetres is >= 0.05f and <= 20 ? centimetres / 100 : throw new ArgumentException("accuracy is 0.05 to 20 centimetres.");
        var skeleton = assets.Skeleton(ped.Female);
        var only = Bones == null ? null : skeleton.Carried(Bones.Select(name => FindBone(skeleton, name)));
        ped.Climbs |= poses.Climbs && only == null;
        return poses.KeyOn(ped, at, accuracy, only, start);
    }

    static string Limb(string bone) => Gta6LimbReach.Limbs.Contains(bone) ? bone
        : throw new ArgumentException($"{ShortName(bone)} can't reach or hold: only {string.Join(", ", Gta6LimbReach.Limbs.Select(ShortName))} can.");

    static int FrameOf(Gta6AnimationProject project, int? frame, string name) =>
        frame is not { } value ? throw new ArgumentException($"Give the frame ({name}).")
        : value >= 0 && value <= project.LastFrame ? value
        : throw new ArgumentException($"Frame {value} is not in the animation, which has frames 0 to {project.LastFrame}. Set a later last frame first.");

    // Null for every bone.
    HashSet<string>? WantedBones(Gta6ScenePart part, Gta6SceneAssets assets) =>
        Bones?.Select(name => FindBone(part, name, assets)).ToHashSet();

    Gta6KeyPlace[] Places(Gta6ScenePart part, Gta6SceneAssets assets)
    {
        var wanted = WantedBones(part, assets);
        return [.. part.Keys.Where(track => wanted == null || wanted.Contains(track.Key)).SelectMany(track => track.Value.Keys
            .Where(frame => frame >= (From ?? 0) && frame <= (To ?? int.MaxValue)).Select(frame => new Gta6KeyPlace(track.Key, frame)))];
    }

    // ------------------------------------------------------------------ names and values

    /// <summary>A bone's name as people write it: without the prefix every one has.</summary>
    public static string ShortName(string bone) => bone.StartsWith("SKEL_", StringComparison.Ordinal) ? bone[5..] : bone;

    /// <summary>The bone meant by a name such as <c>SKEL_L_UpperArm</c>, <c>L_UpperArm</c> or <c>l upper arm</c>.</summary>
    public static string FindBone(Gta6TargetSkeleton skeleton, string name)
    {
        string wanted = Plain(name);
        var bones = skeleton.Bones.Where(Gta6ScenePed.IsPosable).ToArray();
        if (bones.FirstOrDefault(bone => Plain(bone) == wanted) is { } found)
            return found;
        var near = bones.Where(bone => wanted.Length > 0 && Plain(bone).Contains(wanted, StringComparison.Ordinal)).Select(ShortName).ToArray();
        throw new ArgumentException($"There is no bone \"{name}\"." + (near.Length > 0 ? $" Did you mean {string.Join(", ", near.Take(8))}?" : " anim-bones lists them."));
    }

    /// <summary>Whether a name as people write it means a bone.</summary>
    public static bool IsNamed(string bone, string name) => Plain(bone) == Plain(name);

    static string Plain(string name)
    {
        string plain = name.Trim().Replace("_", "").Replace(" ", "").ToLowerInvariant();
        return plain.StartsWith("skel", StringComparison.Ordinal) ? plain[4..] : plain;
    }

    static Vector3 ReadVector(float[] values, string name) => values is { Length: 3 } && values.All(float.IsFinite)
        ? new Vector3(values[0], values[1], values[2]) : throw new ArgumentException($"{name} takes three numbers: x, y, z.");

    static Vector3 ReadDirection(string text)
    {
        // A ped faces -Y with Z up, so its left is +X.
        switch (text.Trim().ToLowerInvariant())
        {
            case "up": return Vector3.UnitZ;
            case "down": return -Vector3.UnitZ;
            case "left": return Vector3.UnitX;
            case "right": return -Vector3.UnitX;
            case "forward": return -Vector3.UnitY;
            case "back": return Vector3.UnitY;
        }
        return text.Contains(',') && ReadThree(text, "a direction") is var direction && direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction)
            : throw new ArgumentException($"\"{text}\" is not a direction: use up, down, left, right, forward, back, or x,y,z.");
    }

    // Three numbers in one text: x,y,z.
    static Vector3 ReadThree(string text, string name) => ReadVector([.. text.Split(',').Select(part =>
        float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : float.NaN)], name);
}
