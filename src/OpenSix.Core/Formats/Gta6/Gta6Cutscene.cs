using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a cutscene take's clip animates, read from the name of the animation it plays.</summary>
public enum Gta6ActorKind { Unknown, Camera, Man, Woman, Creature, Vehicle, Prop }

/// <summary>
/// The actor a cutscene take's clip animates.
/// </summary>
/// <param name="Model">The model its animation names: a vehicle (<c>jet</c>), a prop (<c>prop_am_ticket_plane_01a</c>,
/// <c>ib_cellphone</c>) or a creature kit (<c>crb_gull_herringamerican_m_00</c>); null for people and cameras.</param>
/// <param name="IsFace">Whether the clip animates the actor's face (<c>face_q8@…</c>, facial controls only).</param>
public readonly record struct Gta6CutsceneActor(Gta6ActorKind Kind, string? Model, bool IsFace)
{
    public bool IsPerson => Kind is Gta6ActorKind.Man or Gta6ActorKind.Woman;

    public string Description => Kind switch
    {
        Gta6ActorKind.Camera => "camera cut",
        Gta6ActorKind.Man => IsFace ? "man's face" : "man",
        Gta6ActorKind.Woman => IsFace ? "woman's face" : "woman",
        Gta6ActorKind.Creature => IsFace ? $"face of {Model}" : $"creature {Model}",
        Gta6ActorKind.Vehicle => $"vehicle {Model}",
        Gta6ActorKind.Prop => $"prop {Model}",
        _ => "actor",
    };
}

/// <summary>
/// GTA VI cutscenes: each take is a clip dictionary (<c>cin@&lt;cutscene&gt;_&lt;scene&gt;_p&lt;part&gt;_t&lt;take&gt;.zcd</c>) whose
/// clips are its actors and camera cuts, playing animations from the take's own animation dictionary and from its
/// sections, the <c>-N.zad</c> animation dictionaries beside it. Sections are not time ranges: each holds one kind of
/// actor's animations (the camera, men, women, faces, one vehicle or prop), every animation several actors' shots packed
/// one after another, and each actor clip plays one range of one animation per camera cut, the cuts one after another.
/// </summary>
public static class Gta6Cutscene
{
    const uint CameraFieldOfView = 0x4A5A04F4, CameraTranslation = 0x6DDEF121;

    /// <summary>Whether a clip dictionary is a cutscene take: one that plays animations from sections beside it.</summary>
    public static bool IsTake(Gta6ClipDictionary dictionary) => dictionary.Sections.Any(section => section.Index > 0);

    /// <summary>
    /// Whether a dictionary's clips are a cutscene's: a take, or a section (<c>cin@…-N</c>) shown on its own, whose clips
    /// each animate one kind of actor.
    /// </summary>
    public static bool IsCutscene(Gta6ClipDictionary dictionary) =>
        IsTake(dictionary) || dictionary.Name.StartsWith("cin@", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The entries of a take's sections among the entries of the archive that holds it, by index: found by the name
    /// <c>&lt;take&gt;-&lt;index&gt;</c>'s hash, which names entries whether or not their names are known.
    /// </summary>
    public static IReadOnlyDictionary<int, Rpf9Entry> FindSections(Gta6ClipDictionary take, IEnumerable<Rpf9Entry> entries)
    {
        var wanted = take.MissingSections.ToDictionary(section =>
            Rpf9Names.Hash(section.Name ?? Gta6AnimationDictionary.SectionName(take.Name, section.Index)), section => section.Index);
        var found = new Dictionary<int, Rpf9Entry>();
        foreach (var entry in entries)
            if (entry is { IsResource: true, Flags: Gta6AnimationDictionary.ResourceKind, NameHash: ulong hash } && wanted.TryGetValue(hash, out int index))
                found.TryAdd(index, entry);
        return found;
    }

    /// <summary>The take with the sections found among the entries of the archive that holds it attached.</summary>
    public static Gta6ClipDictionary AttachSections(Gta6ClipDictionary take, Rpf9Archive archive) =>
        take.AttachSections(FindSections(take, archive.Entries).Values
            .Select(entry => Gta6AnimationDictionary.Load(archive.Extract(entry), entry.ResourceFlags!.Value)));

    /// <summary>
    /// What a take's clip animates, from its animation's name (<c>cinematic_q8@female@0@60_1</c> is a woman,
    /// <c>face_q8@biped@0@60_0</c> a man's face, <c>cinematic_q8@jet-jet_base_spec_preset0@0@60_0</c> the jet), or from
    /// its tracks or the clip's name (<c>rs_camera_2</c>) for a camera.
    /// </summary>
    public static Gta6CutsceneActor Actor(Gta6Clip clip)
    {
        var animation = clip.Animations.FirstOrDefault();
        if (animation == null)
            return new Gta6CutsceneActor(clip.Name.StartsWith("rs_camera", StringComparison.OrdinalIgnoreCase) ? Gta6ActorKind.Camera : Gta6ActorKind.Unknown, null, false);
        if (animation.Tracks.Any(track => track.Type is CameraFieldOfView || track.Type == CameraTranslation && track.BoneId == 0))
            return new Gta6CutsceneActor(Gta6ActorKind.Camera, null, false);
        return Actor(animation.Name);
    }

    /// <summary>What a cutscene animation animates, from its name: <c>&lt;set&gt;_q&lt;bits&gt;@&lt;actor&gt;@&lt;n&gt;@&lt;fps&gt;_&lt;k&gt;</c>.</summary>
    public static Gta6CutsceneActor Actor(string animationName)
    {
        string[] fields = Gta6ClipDictionary.ShortName(animationName, ".anim").ToLowerInvariant().Split('@');
        if (fields.Length < 2)
            return new Gta6CutsceneActor(Gta6ActorKind.Unknown, null, false);
        bool face = fields[0].StartsWith("face", StringComparison.Ordinal);
        string actor = fields[1];
        if (actor == "player")
            return new Gta6CutsceneActor(Gta6ActorKind.Camera, null, false);
        if (actor is "biped" or "male" || actor.StartsWith("male_", StringComparison.Ordinal))
            return new Gta6CutsceneActor(Gta6ActorKind.Man, null, face);
        if (actor is "female" || actor.StartsWith("female_", StringComparison.Ordinal))
            return new Gta6CutsceneActor(Gta6ActorKind.Woman, null, face);
        if (Gta6CreatureKits.IsKit(actor))
            return new Gta6CutsceneActor(Gta6ActorKind.Creature, actor, face);
        // Vehicles are named <model>-<model>_<livery>_preset<n>.
        int dash = actor.IndexOf('-');
        if (dash > 0)
            return new Gta6CutsceneActor(Gta6ActorKind.Vehicle, actor[..dash], face);
        return new Gta6CutsceneActor(Gta6ActorKind.Prop, actor, face);
    }
}
