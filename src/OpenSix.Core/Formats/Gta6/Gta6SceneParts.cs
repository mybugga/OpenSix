using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A place and turn, which carries what is given relative to it into the space it is in.</summary>
public readonly record struct Gta6Placement(Vector3 Position, Quaternion Turn)
{
    public static readonly Gta6Placement None = new(Vector3.Zero, Quaternion.Identity);

    public Vector3 Apply(Vector3 point) => Position + Vector3.Transform(point, Turn);
    public Vector3 Undo(Vector3 point) => Vector3.Transform(point - Position, Quaternion.Conjugate(Turn));
    public Gta6Placement Apply(Gta6Placement inner) => new(Apply(inner.Position), Quaternion.Normalize(Turn * inner.Turn));
    public Gta6Placement Undo(Gta6Placement placed) => new(Undo(placed.Position), Quaternion.Normalize(Quaternion.Conjugate(Turn) * placed.Turn));
    public static Gta6Placement Lerp(Gta6Placement from, Gta6Placement to, float t) => new(Vector3.Lerp(from.Position, to.Position, t), Quaternion.Slerp(from.Turn, to.Turn, t));

    /// <summary>A placement in a scene, whose front is -Y, as the game has it: ahead is +Y there, and right +X.</summary>
    internal Gta6Placement InGame => new(Position with { X = -Position.X, Y = -Position.Y }, Turn with { X = -Turn.X, Y = -Turn.Y });
}

/// <summary>
/// A ped, object, effect or camera of an animation project's scene, with its keys. In a scene, Z is up and what isn't turned faces -Y with its
/// left at +X, as a ped's skeleton rests; the game's own models face +Y (<see cref="Gta6SceneModel.Facing"/>).
/// </summary>
public abstract class Gta6ScenePart : Gta6KeyTracks
{
    /// <summary>What the scene's other parts and the command line know it by; no two parts share one.</summary>
    public required string Name { get; set; }

    /// <summary>Where it stands, in metres; its Z is the height over the ground. An effect that is on something: from there.</summary>
    public Vector3 At { get; set; }

    /// <summary>Degrees about the vertical, counterclockwise from above.</summary>
    public float Heading { get; set; }

    protected Quaternion HeadingTurn => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Heading * MathF.PI / 180);

    /// <summary>The bone whose keys move the whole of it; null for what has no keys.</summary>
    public abstract string? MovingBone { get; }

    /// <summary>Whether it does anything, by keys or holds or by itself. A ped without either is left to do as it likes in the game.</summary>
    public abstract bool Acts { get; }

    /// <summary>Whether effects can play on it. A box can't have any: it isn't there in the game.</summary>
    public virtual bool CarriesEffects => true;

    protected void CopyTo(Gta6ScenePart other)
    {
        (other.At, other.Heading) = (At, Heading);
        CopyKeysTo(other);
    }
}

/// <summary>An effect or a camera, which can be turned every way where it is put and go with something. Nobody holds on to it or has it in the hand.</summary>
public abstract class Gta6TurnedPart : Gta6ScenePart
{
    /// <summary>The ped or object it goes with; null for a place of the scene.</summary>
    public string? On { get; set; }

    /// <summary>The bone or spot of it; null for the whole of it.</summary>
    public string? Spot { get; set; }

    /// <summary>How it is turned about its own axes, after <see cref="Gta6ScenePart.Heading"/>.</summary>
    public Quaternion Turn { get; set; } = Quaternion.Identity;

    /// <summary>Where it is and how it is turned, from what it is on.</summary>
    public Gta6Placement Placed => new(At, Quaternion.Normalize(HeadingTurn * Turn));

    public override bool Acts => true;
    public override bool CarriesEffects => false;

    protected void CopyTo(Gta6TurnedPart other)
    {
        (other.Turn, other.On, other.Spot) = (Turn, On, Spot);
        base.CopyTo(other);
    }
}

/// <summary>Something that is held from one frame to another.</summary>
public abstract record Gta6Hold(int From, int To)
{
    /// <summary>What is left of it after another hold that took its first frames.</summary>
    internal virtual Gta6Hold After(int frame) => this with { From = frame + 1 };

    /// <summary>The shape the hand has that holds on or has the object, until it lets go; null for as its keys have it.</summary>
    public Gta6HandPose? HandPose { get; init; }

    /// <summary>The bone that holds: a hand or foot, or where on a ped the object is.</summary>
    public abstract string? Holding { get; }

    /// <summary>How much the hand has <see cref="HandPose"/> at a frame, 0 to 1.</summary>
    public abstract float Closed(float frame);

    /// <summary>From 0 to 1, slowly at both ends.</summary>
    internal static float Smooth(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Puts a hold among others, in the order they start. What is held is in one place at a time: those of the same thing keep
    /// the frames the new one leaves them.
    /// </summary>
    internal static void Put<T>(List<T> holds, T hold, Func<T, bool> same) where T : Gta6Hold
    {
        foreach (var other in holds.Where(other => same(other) && other.To >= hold.From && other.From <= hold.To).ToArray())
        {
            holds.Remove(other);
            if (other.From < hold.From)
                holds.Add(other with { To = hold.From - 1 });
            if (other.To > hold.To)
                holds.Add((T)other.After(hold.To));
        }
        holds.Add(hold);
        T[] ordered = [.. holds.OrderBy(other => other.From)];
        holds.Clear();
        holds.AddRange(ordered);
    }
}

/// <summary>
/// A hand or foot kept on a point while the rest of the body moves: on the steering wheel, a wall, a car that is lifted, another
/// ped's hand. The arm or leg bends to reach it (<see cref="Gta6LimbReach"/>).
/// </summary>
/// <param name="Limb">The hand or foot (<see cref="Gta6LimbReach.Limbs"/>).</param>
/// <param name="On">The ped or object the point is on and moves with; null for a point of the scene.</param>
/// <param name="Spot">A bone of it (a ped's hand, a car's <c>steeringwheel</c>) to measure from; null for its own place.</param>
/// <param name="Point">Where the wrist or ankle is, from there, in metres.</param>
/// <param name="Turn">How the hand or foot is turned, relative to there; null for a hand that goes along with its forearm, and a foot as its keys have it.</param>
public sealed record Gta6LimbHold(string Limb, int From, int To, string? On, string? Spot, Vector3 Point, Quaternion? Turn = null) : Gta6Hold(From, To)
{
    /// <summary>The frames the limb takes to come to the point and to leave it.</summary>
    public const int Ease = 5;

    /// <summary>How much the point has the limb at a frame, 0 to 1.</summary>
    public float Weight(float frame) => Smooth(1 - Math.Max(From - frame, frame - To) / Ease);

    public override string Holding => Limb;

    /// <summary>The hand closes on its way to the point and opens as it leaves it.</summary>
    public override float Closed(float frame) => Weight(frame);
}

/// <summary>A ped of the scene: Jason or Lucia, posed by keys for its <c>SKEL_</c> bones, relative to the rest pose.</summary>
public sealed class Gta6ScenePed : Gta6ScenePart
{
    public const string RootBone = "SKEL_ROOT";

    public bool Female { get; set; }

    /// <summary>The object whose <see cref="Seat"/> the ped sits in; it is there then and not at <see cref="Gta6ScenePart.At"/>.</summary>
    public string? SeatOf { get; set; }

    /// <summary>The seat's bone, such as <c>seat_dside_f</c>.</summary>
    public string? Seat { get; set; }

    /// <summary>Whether the game carries the ped up and down with the clip, as up a wall. Without it a ped that rises comes down when the clip ends.</summary>
    public bool Climbs { get; set; }

    public List<Gta6LimbHold> Holds { get; } = [];

    /// <summary>Holds a hand or foot; what it was held on before keeps the frames that are left.</summary>
    public void Hold(Gta6LimbHold hold) => Gta6Hold.Put(Holds, hold, other => other.Limb == hold.Limb);

    /// <summary>What it looks at and when, one after the other.</summary>
    public List<Gta6Look> Looks { get; } = [];

    /// <summary>Has it look at something; what it looked at before keeps the frames that are left.</summary>
    public void Look(Gta6Look look) => Gta6Hold.Put(Looks, look, _ => true);

    /// <summary>Its place in the scene when it isn't seated.</summary>
    public Gta6Placement Standing => new(At, HeadingTurn);

    public override string MovingBone => RootBone;
    public override bool Acts => Keys.Count > 0 || Holds.Count > 0 || Looks.Count > 0;

    /// <summary>Whether its keys have it somewhere before a frame.</summary>
    internal bool MovesBefore(int frame) => Keys.TryGetValue(RootBone, out var track) && track.Keys[0] < frame;

    /// <summary>The bones of a skeleton that a clip can turn.</summary>
    public static bool IsPosable(string bone) => bone.StartsWith("SKEL_", StringComparison.Ordinal);

    /// <summary>A bone's pose at a frame. Without keys a finger hangs as it does by itself, and every other bone rests.</summary>
    public Gta6PoseKey Sample(Gta6TargetSkeleton skeleton, string bone, float frame) =>
        !Keys.ContainsKey(bone) && skeleton.Hanging.TryGetValue(bone, out var turn) ? new Gta6PoseKey(turn) : Sample(bone, frame);

    /// <summary>The pose that its keys have the ped in at a frame, in local transforms.</summary>
    public void Pose(Gta6TargetSkeleton skeleton, float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        for (int i = 0; i < pose.Length; i++)
        {
            (pose[i].Translation, pose[i].Rotation) = (skeleton.RestTranslation[i], skeleton.RestRotation[i]);
            if (!IsPosable(skeleton.Bones[i]))
                continue;
            var key = Sample(skeleton, skeleton.Bones[i], frame);
            pose[i].Rotation = Quaternion.Normalize(pose[i].Rotation * key.Rotation);
            if (i == skeleton.Root)
                pose[i].Translation += key.Offset;
        }
    }

    /// <summary>
    /// Makes the ped end in the pose it starts in, so that the animation can go on and on: the keys of the last frames give way to
    /// the first pose. How far the ped has come and turned by then stays.
    /// </summary>
    /// <param name="last">The animation's last frame.</param>
    /// <param name="frames">How many frames before it lose their keys.</param>
    public void Close(Gta6TargetSkeleton skeleton, int last, int frames)
    {
        foreach (string bone in Keys.Keys.ToArray())
            End(bone, last, frames, bone == RootBone ? RootAgain(skeleton, last) : Sample(bone, 0));
    }

    // The root's first pose, where the ped has come to by the last frame. The clip of one that hasn't gone a step or sits is played in
    // place: it comes all the way back.
    Gta6PoseKey RootAgain(Gta6TargetSkeleton skeleton, int last)
    {
        var first = Sample(RootBone, 0);
        if (SeatOf != null)
            return first;
        var (rest, at, turn) = (skeleton.RestRotation[skeleton.Root], skeleton.RestTranslation[skeleton.Root], TurnedBy(skeleton, last));
        // Hips that aren't over the ped's place go round it as the ped turns.
        var start = Vector3.Transform(at + first.Offset, turn) - at;
        var way = Sample(RootBone, last).Offset - start;
        way.Z = Climbs ? way.Z : 0;
        return first with { Offset = Gta6MoverTravel.Travels(way) ? start + way : start, Rotation = Quaternion.Conjugate(rest) * turn * rest * first.Rotation };
    }

    /// <summary>How far about the vertical the ped has turned by a frame since its first key. Less than a turn is the sway of its hips.</summary>
    internal Quaternion TurnedBy(Gta6TargetSkeleton skeleton, float frame)
    {
        var rest = skeleton.RestRotation[skeleton.Root];
        var start = Keys.TryGetValue(RootBone, out var track) ? track.Values[0] : Gta6PoseKey.Rest;
        return Gta6MoverTravel.Turned(rest * Sample(RootBone, frame).Rotation * Quaternion.Conjugate(rest * start.Rotation));
    }

    public Gta6ScenePed Clone()
    {
        var copy = new Gta6ScenePed { Name = Name, Female = Female, SeatOf = SeatOf, Seat = Seat, Climbs = Climbs };
        CopyTo(copy);
        copy.Holds.AddRange(Holds);
        copy.Looks.AddRange(Looks);
        return copy;
    }
}

/// <summary>
/// An object kept in a ped's hand, on another bone, on another object or at a place of the scene, and moving with it: a gun,
/// a bottle, a box that is carried, a crate on a truck.
/// </summary>
/// <param name="On">The ped or object that has it; null for a place of the scene.</param>
/// <param name="Spot">The bone it is on; null for the place of the ped or object.</param>
/// <param name="Point">Where the object is from there, in metres.</param>
/// <param name="Turn">How it is turned, relative to there.</param>
/// <param name="Thrown">Whether it comes there through the air from where it was let go before. Otherwise it lies there until it is taken.</param>
/// <param name="Falls">Whether it falls to the ground when it is let go.</param>
public sealed record Gta6ObjectHold(int From, int To, string? On, string? Spot, Vector3 Point, Quaternion Turn, bool Thrown = false, bool Falls = false) : Gta6Hold(From, To)
{
    /// <summary>The frames an object that is taken otherwise than it lies there takes to come right in the hand.</summary>
    internal const int Ease = 5;

    // It was caught before, and comes back from the other one's hand.
    internal override Gta6Hold After(int frame) => this with { From = frame + 1, Thrown = false };

    /// <summary>The frame from which it is right in the hand: at once when it has been there from the start, or is caught.</summary>
    internal int Settled => From > 0 && !Thrown ? From + Ease : From;

    public override string? Holding => Spot;

    /// <summary>The hand closes when it takes the object, and is closed already when it has it from the start.</summary>
    public override float Closed(float frame) => Math.Min(From > 0 ? Smooth((frame - From) / Ease) : 1, 1 - Smooth((frame - To) / Ease));
}

/// <summary>What a scene's object is: a plain box (a wall, a floor, a table), or one of the game's vehicles, props or weapons.</summary>
public enum Gta6ObjectKind { Box, Vehicle, Prop, Weapon }

/// <summary>
/// Something the peds do something with. Its keys move and turn it from where it stands, or from where it was let go, and others
/// move the parts its model has (<see cref="Gta6ModelParts"/>): a lid, a door, blades.
/// </summary>
public sealed partial class Gta6SceneObject : Gta6ScenePart
{
    /// <summary>The bone the keys of the whole object are for; those of its parts are for the model's bones.</summary>
    public const string Track = "PLACE";

    readonly List<Gta6ObjectHold> holds = [];

    /// <summary>What has the object and when, one after the other.</summary>
    public IReadOnlyList<Gta6ObjectHold> Holds => holds;

    public required Gta6ObjectKind Kind { get; init; }

    /// <summary>The game's name of the vehicle, prop or weapon; null for a box.</summary>
    public string? Model { get; set; }

    /// <summary>A box's width, depth and height in metres.</summary>
    public Vector3 Size { get; set; } = Vector3.One;

    /// <summary>Whether it is in the game already: the scene is played at the nearest one there and brings none of its own.</summary>
    public bool InWorld { get; set; }

    /// <summary>
    /// Whether a vehicle's engine runs in the game: its rotors turn, its lights and sounds are on, and with the player in it, it goes on at
    /// the speed it has when the scene is over.
    /// </summary>
    public bool EngineOn { get; set; }

    public override string MovingBone => Track;
    public override bool Acts => Keys.Count > 0 || holds.Count > 0;
    public override bool CarriesEffects => Kind != Gta6ObjectKind.Box;

    /// <summary>
    /// Whether it has a clip of its own in the game: it does something, and is no box, which only stands for something of the world, and no
    /// weapon, which the game only carries.
    /// </summary>
    public bool PlaysClip => Acts && Kind is not (Gta6ObjectKind.Box or Gta6ObjectKind.Weapon);

    /// <summary>Who or what has the object at a frame.</summary>
    public Gta6ObjectHold? HoldAt(float frame) => holds.Find(hold => hold.From <= frame && frame <= hold.To);

    /// <summary>Gives the object to a holder; those that had it keep the frames that are left.</summary>
    public void Hold(Gta6ObjectHold hold) => Gta6Hold.Put(holds, hold, _ => true);

    public int Release(Predicate<Gta6ObjectHold> which) => holds.RemoveAll(which);

    /// <summary>Changes holds; one that is changed keeps its frames.</summary>
    internal void ChangeHolds(Func<Gta6ObjectHold, Gta6ObjectHold> change)
    {
        for (int i = 0; i < holds.Count; i++)
            holds[i] = change(holds[i]);
    }

    /// <summary>The hold that let the object go last before a frame: its keys move it from there.</summary>
    public Gta6ObjectHold? LetGoBefore(int frame) => holds.FindLast(hold => hold.To < frame);

    /// <summary>Keys the object's place. One that was let go before is keyed there first, so that it moves from there.</summary>
    public void KeyPlace(int frame, Gta6PoseKey key)
    {
        if (LetGoBefore(frame) is { } last && (!Keys.TryGetValue(Track, out var track) || !track.Keys.Any(at => at >= last.To && at < frame)))
            SetKey(new Gta6KeyPlace(Track, last.To), Sample(Track, last.To));
        SetKey(new Gta6KeyPlace(Track, frame), key);
    }

    /// <summary>
    /// Has the object and its parts end as they start, so that the animation can go on and on: the keys of the last frames give way to how
    /// it is at first. One that someone has had stays where it was let go.
    /// </summary>
    /// <param name="back">Whether it comes back from where its keys have taken it. Without it only its sway is undone.</param>
    public void Close(int last, int frames, bool back)
    {
        bool stays = holds.Count > 0 || !back && Gta6MoverTravel.Travels(Sample(Track, last).Offset - Sample(Track, 0).Offset);
        foreach (string bone in Keys.Keys.Where(bone => bone != Shot && (bone != Track || !stays)).ToArray())
            End(bone, last, frames, Sample(bone, 0));
    }

    /// <summary>Its place at a frame while nobody has had it, with <paramref name="low"/> the height of the model's lowest point.</summary>
    internal Gta6Placement Place(float frame, float low)
    {
        var key = Sample(Track, frame);
        return new Gta6Placement(At + key.Offset + new Vector3(0, 0, Gta6Scene.Ground - low), Quaternion.Normalize(HeadingTurn * key.Rotation));
    }

    public Gta6SceneObject Clone()
    {
        var copy = new Gta6SceneObject { Name = Name, Kind = Kind, Model = Model, Size = Size, InWorld = InWorld, EngineOn = EngineOn };
        CopyTo(copy);
        copy.holds.AddRange(holds);
        return copy;
    }
}
