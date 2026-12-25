using System.Numerics;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A piece of a model that moves by itself.</summary>
/// <param name="Bone">The bone it hangs on, by the name it has in the model.</param>
/// <param name="On">The part that carries it; null when the object itself does.</param>
/// <param name="Size">Its longest side in metres, with the parts it carries.</param>
public sealed record Gta6ModelPart(string Bone, string? On, float Size);

/// <summary>
/// The pieces of a model that move by themselves: a windmill's blades, a hatch, a car's doors and wheels. Each hangs on a bone of
/// the model's skeleton. What a model has in one piece can't be moved apart.
/// </summary>
public sealed class Gta6ModelParts
{
    // The bones a car's metal is dented with.
    const string DentPrefix = "deform_";

    // How far a running engine turns a rotor in a frame, to be seen turning: the game's own are faster than that can be.
    const float RotorTurn = 25 * MathF.PI / 180;

    readonly Skeleton skeleton;
    readonly Gta6TargetSkeleton? rest;
    // The bones that a running engine turns, each with what it turns about, in its own axes.
    readonly (int Bone, Vector3 Axis)[] rotors;

    internal Gta6ModelParts(Skeleton skeleton, IReadOnlyList<Drawable> drawables)
    {
        this.skeleton = skeleton;
        // One with a bone that is squashed flat can't be posed.
        rest = skeleton.Bones.All(bone => Matrix4x4.Invert(bone.Global, out _) && Matrix4x4.Decompose(bone.Local, out _, out _, out _)) ? Gta6TargetSkeleton.Of(skeleton) : null;
        All = rest == null ? [] : FindParts(skeleton.Bones, drawables);
        // What hangs on a rotor turns with it.
        bool TurnsWith(string? carrier) => carrier != null && (RotorAxis(carrier) != null || TurnsWith(Find(carrier)!.On));
        rotors = [.. All.Where(part => RotorAxis(part.Bone) != null && !TurnsWith(part.On)).Select(part => (IndexOf(part.Bone),
            Vector3.Transform(RotorAxis(part.Bone)!.Value, Quaternion.Conjugate(PlaceOf(RestPose(), IndexOf(part.Bone)).Turn))))];
    }

    // What a rotor or propeller turns about in the model's space, by its bone's name; null for another bone.
    static Vector3? RotorAxis(string bone) => bone.ToLowerInvariant() switch
    {
        "rotor_main" or "rotor_main_slow" or "rotor_main_fast" => Vector3.UnitZ,
        "rotor_rear" or "rotor_rear_slow" or "rotor_rear_fast" => Vector3.UnitX,
        var name when name.StartsWith("prop_", StringComparison.Ordinal) && name.Length > 5 && char.IsAsciiDigit(name[5]) => Vector3.UnitY,
        _ => null,
    };

    /// <summary>The parts, the biggest first.</summary>
    public IReadOnlyList<Gta6ModelPart> All { get; }

    /// <summary>The part meant by a name; null when the model has none of it.</summary>
    public Gta6ModelPart? Find(string name) => All.FirstOrDefault(part => part.Bone.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The parts an object of this model has keys for.</summary>
    public IEnumerable<Gta6ModelPart> Moved(Gta6SceneObject thing) => thing.Keys.Keys.Where(bone => bone != Gta6SceneObject.Track).Select(Find).OfType<Gta6ModelPart>();

    /// <summary>
    /// Writes an object's keys for its parts at a frame over the model's rest pose, in local transforms. A running engine turns the rotors that
    /// have no keys, as the game does it by itself.
    /// </summary>
    public void Pose(Gta6SceneObject thing, float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        foreach (var part in Moved(thing))
        {
            int bone = IndexOf(part.Bone);
            var key = thing.Sample(part.Bone, frame);
            pose[bone].Rotation = Quaternion.Normalize(pose[bone].Rotation * key.Rotation);
            // The move is given along the object's sides, and made along those of the bone that carries this one.
            pose[bone].Translation += Vector3.Transform(key.Offset, Quaternion.Conjugate(Gta6SceneModel.Facing * PlaceOf(RestPose(), rest!.Parents[bone]).Turn));
        }
        foreach (var (bone, axis) in rotors.Where(rotor => thing.EngineOn && !thing.Keys.ContainsKey(rest!.Bones[rotor.Bone])))
            pose[bone].Rotation = Quaternion.Normalize(pose[bone].Rotation * Quaternion.CreateFromAxisAngle(axis, frame * RotorTurn % (2 * MathF.PI)));
    }

    /// <summary>Where a bone is at a frame in the model's space; null when nothing can have moved it.</summary>
    internal Gta6Placement? PlaceOf(Gta6SceneObject thing, string bone, float frame) =>
        (thing.EngineOn && rotors.Length > 0 || Moved(thing).Any()) && IndexOf(bone) is >= 0 and var index ? PlaceOf(PoseAt(thing, frame), index) : null;

    /// <summary>The turn that takes a part's own axes at a frame to directions in the object's space.</summary>
    public Quaternion Axes(Gta6SceneObject thing, string part, float frame) => Quaternion.Normalize(Gta6SceneModel.Facing * PlaceOf(PoseAt(thing, frame), IndexOf(part)).Turn);

    /// <summary>
    /// The turn that takes a part's move (<see cref="Gta6PoseKey.Offset"/>) to the way it goes in the object's space at a frame: it goes along
    /// with what carries the part, once that has turned.
    /// </summary>
    public Quaternion Way(Gta6SceneObject thing, string part, float frame)
    {
        int carrier = rest!.Parents[IndexOf(part)];
        var (before, now) = (PlaceOf(RestPose(), carrier).Turn, PlaceOf(PoseAt(thing, frame), carrier).Turn);
        return Quaternion.Normalize(Gta6SceneModel.Facing * now * Quaternion.Conjugate(Gta6SceneModel.Facing * before));
    }

    /// <summary>Each bone's turn and place from the one that carries it, in every frame, for an object's clip; none when the model can't be posed.</summary>
    /// <param name="all">Whether the bones that don't move are among them.</param>
    internal IReadOnlyList<(string Bone, Quaternion[] Rotation, Vector3[] Translation)> Tracks(Gta6SceneObject thing, int frames, bool all)
    {
        if (rest == null)
            return [];
        int[] bones = [.. Enumerable.Range(0, rest.Bones.Length).Where(bone => all && rest.Bones[bone].Length > 0 || Moved(thing).Any(part => IndexOf(part.Bone) == bone))];
        var poses = Enumerable.Range(0, frames).Select(frame => PoseAt(thing, frame)).ToArray();
        return [.. bones.Select(bone => (rest.Bones[bone], Array.ConvertAll(poses, pose => pose[bone].Rotation), Array.ConvertAll(poses, pose => pose[bone].Translation)))];
    }

    int IndexOf(string bone) => rest == null ? -1 : Array.FindIndex(rest.Bones, name => name.Equals(bone, StringComparison.OrdinalIgnoreCase));

    (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] RestPose() => [.. rest!.RestRotation.Zip(rest.RestTranslation, (rotation, translation) => (translation, rotation, Vector3.One))];

    (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] PoseAt(Gta6SceneObject thing, float frame)
    {
        var pose = RestPose();
        Pose(thing, frame, pose);
        return pose;
    }

    // A bone's place in the model's space; the model's own for no bone.
    Gta6Placement PlaceOf((Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] pose, int bone)
    {
        var place = Gta6Placement.None;
        for (; bone >= 0; bone = rest!.Parents[bone])
            place = new Gta6Placement(pose[bone].Translation, pose[bone].Rotation).Apply(place);
        return place;
    }

    static Gta6ModelPart[] FindParts(List<Bone> bones, IReadOnlyList<Drawable> drawables)
    {
        // What each bone has drawn on it, in the end with what it carries: how many bones and how far that reaches.
        var drawn = new (int Bones, Vector3 Low, Vector3 High)[bones.Count];
        Array.Fill(drawn, (0, new Vector3(float.MaxValue), new Vector3(float.MinValue)));
        bool loose = false;
        foreach (var geometry in drawables.SelectMany(drawable => drawable.Lods.FirstOrDefault(lod => lod.Count > 0) ?? []).Where(geometry => geometry.LayoutMatchesStride()))
            foreach (var (bone, at) in Gta6VehicleBody.VertexBones(geometry).Zip(geometry.Positions()))
                if (bone >= 0 && bone < drawn.Length)
                    drawn[bone] = (1, Vector3.Min(drawn[bone].Low, at), Vector3.Max(drawn[bone].High, at));
                else
                    loose = true;
        var own = Array.ConvertAll(drawn, bone => bone.Bones);
        int whole = own.Sum() + (loose ? 1 : 0);
        for (int i = drawn.Length - 1; i > 0; i--)
            if (bones[i].Parent is >= 0 and var parent && parent < i)
                drawn[parent] = (drawn[parent].Bones + drawn[i].Bones, Vector3.Min(drawn[parent].Low, drawn[i].Low), Vector3.Max(drawn[parent].High, drawn[i].High));
        // Those that move something and not everything. One that only holds another in its place is left out for that one.
        bool IsPart(int i) => drawn[i].Bones > 0 && drawn[i].Bones < whole && bones[i].Name.Length > 0 && !bones[i].Name.StartsWith(DentPrefix, StringComparison.OrdinalIgnoreCase) &&
            (own[i] > 0 || Enumerable.Range(i + 1, drawn.Length - i - 1).Count(child => bones[child].Parent == i && drawn[child].Bones > 0) > 1);
        var parts = Enumerable.Range(0, drawn.Length).Where(IsPart).ToHashSet();
        string? Carrier(int i)
        {
            do
                i = bones[i].Parent;
            while (i >= 0 && !parts.Contains(i));
            return i < 0 ? null : bones[i].Name;
        }
        return [.. parts.Select(i => (Part: i, Side: drawn[i].High - drawn[i].Low)).Select(part => new Gta6ModelPart(bones[part.Part].Name, Carrier(part.Part), Math.Max(part.Side.X, Math.Max(part.Side.Y, part.Side.Z))))
            .OrderByDescending(part => part.Size)];
    }
}
