using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a scene needs of the game to be posed: the peds' skeletons and the objects' models.</summary>
/// <param name="Skeleton">The skeleton of Lucia (true) or Jason.</param>
/// <param name="Model">An object's model.</param>
/// <param name="Clips">Clips to take movements from for Lucia (true) or Jason, by a dictionary's name or a file's (<see cref="Gta6ClipLibrary.Read"/>).</param>
/// <param name="Effects">The game's particle dictionaries by name (<see cref="Gta6ParticleLibrary.Read"/>).</param>
/// <param name="Sits">The dictionary and name of the clip that the game's people sit with in a vehicle's seat (<see cref="Gta6SeatClips.Find"/>).</param>
public sealed record Gta6SceneAssets(Func<bool, Gta6TargetSkeleton> Skeleton, Func<Gta6SceneObject, Gta6SceneModel> Model, Func<string, bool, Gta6ClipDictionary>? Clips = null,
    Func<string, Gta6ParticleEffects>? Effects = null, Func<Gta6SceneObject, string, (string Dictionary, string Clip)>? Sits = null)
{
    /// <summary>
    /// The bones that can have keys: a ped's <c>SKEL_</c> bones; an object's place, a gun's shots, and the parts of its model, the biggest first; a camera's place
    /// and field of view. An effect has none.
    /// </summary>
    public IReadOnlyList<string> Bones(Gta6ScenePart part) => part switch
    {
        Gta6ScenePed ped => [.. Skeleton(ped.Female).Bones.Where(Gta6ScenePed.IsPosable)],
        Gta6SceneObject thing => [Gta6SceneObject.Track, .. Model(thing).Weapon is { Shoots: true } ? new[] { Gta6SceneObject.Shot } : [], .. Model(thing).Parts.All.Select(moving => moving.Bone)],
        Gta6SceneCamera => Gta6SceneCamera.Tracks,
        _ => [],
    };

    /// <summary>The pose of one of these bones at a frame, by its keys or as it is without any.</summary>
    public Gta6PoseKey Sample(Gta6ScenePart part, string bone, float frame) => part is Gta6ScenePed ped ? ped.Sample(Skeleton(ped.Female), bone, frame) : part.Sample(bone, frame);

    /// <summary>What an effect is made of, with its changes made.</summary>
    public Gta6ParticleEffectParts Made(Gta6SceneEffect effect) => Gta6ParticleAddon.Parts(EffectsOf(effect.Particles.Dictionary), effect.Particles.Effect, effect.Particles.Changes);

    internal Gta6ParticleEffects EffectsOf(string dictionary) => (Effects ?? throw new ArgumentException("There are no effects to play here."))(dictionary);
}

/// <summary>Poses an animation project's peds and objects together: seated peds in their seats, held hands and feet on their points.</summary>
/// <param name="meanwhile">
/// What Lucia (true) or Jason does with the rest of the body while only a part of it plays the animation (<see cref="Gta6PlaySettings.Part"/>),
/// to see it as the game shows it. Without it the scene is as its keys have it.
/// </param>
public sealed partial class Gta6Scene(Gta6AnimationProject project, Gta6SceneAssets assets, Func<bool, Gta6ClipPoses>? meanwhile = null)
{
    /// <summary>The height of the ground: Jason's origin is a metre over what he stands on.</summary>
    public const float Ground = -1;

    /// <summary>What a place whose height counts from the ground is moved by.</summary>
    public static readonly Vector3 OnGround = new(0, 0, Ground);

    const float Gravity = 9.81f;

    public Gta6AnimationProject Project => project;

    // Who is asked where it is, and because of whom.
    sealed record Asked(string Name, Asked? By)
    {
        // Far more than the parts of a scene can need of each other.
        const int Most = 64;

        readonly int count = (By?.count ?? 0) + 1;

        public static bool Has(Asked? asked, string? name) => asked != null && (asked.Name == name || Has(asked.By, name));

        public void Check()
        {
            if (count > Most)
                throw new ArgumentException($"{Name} is on something that is on it.");
        }
    }

    /// <summary>An object's place at a frame.</summary>
    public Gta6Placement Place(Gta6SceneObject thing, float frame) => Place(thing, frame, null);

    Gta6Placement Place(Gta6SceneObject thing, float frame, Asked? asked)
    {
        for (int i = thing.Holds.Count - 1; i >= 0; i--)
            if (thing.Holds[i].From <= frame)
                return frame <= thing.Holds[i].To ? Held(thing, i, frame, asked) : LetGo(thing, i, frame, asked);
        return thing.Place(frame, assets.Model(thing).Low.Z);
    }

    // The place of an object while something has it.
    Gta6Placement Held(Gta6SceneObject thing, int index, float frame, Asked? asked)
    {
        var hold = thing.Holds[index];
        var by = new Asked(thing.Name, asked);
        by.Check();
        var grip = new Gta6Placement(hold.Point, hold.Turn);
        if (frame < hold.Settled)
        {
            float taken = (frame - hold.From) / Gta6ObjectHold.Ease;
            var lay = index == 0 ? thing.Place(hold.From, assets.Model(thing).Low.Z) : LetGo(thing, index - 1, hold.From, asked);
            grip = Gta6Placement.Lerp(Spot(hold.On, hold.Spot, hold.From, by).Undo(lay), grip, Gta6Hold.Smooth(taken));
        }
        return Spot(hold.On, hold.Spot, frame, by).Apply(grip);
    }

    // The place of an object that a hold has let go of: on its way to the next one, falling, or where it was and moved from there by its keys.
    Gta6Placement LetGo(Gta6SceneObject thing, int index, float frame, Asked? asked)
    {
        var hold = thing.Holds[index];
        var start = Held(thing, index, hold.To, asked);
        if (index + 1 < thing.Holds.Count && thing.Holds[index + 1] is { Thrown: true } next)
        {
            float t = (frame - hold.To) / (next.From - hold.To), flight = (next.From - hold.To) / project.FramesPerSecond;
            var way = Gta6Placement.Lerp(start, Held(thing, index + 1, next.From, asked), t);
            return way with { Position = way.Position + new Vector3(0, 0, Gravity / 2 * flight * flight * t * (1 - t)) };
        }
        if (hold.Falls)
        {
            float time = (frame - hold.To) / project.FramesPerSecond, least = Math.Min(start.Position.Z, Ground - Lowest(assets.Model(thing), start.Turn));
            return start with { Position = start.Position with { Z = Math.Max(least, start.Position.Z - Gravity / 2 * time * time) } };
        }
        var (then, now) = (thing.Sample(Gta6SceneObject.Track, hold.To), thing.Sample(Gta6SceneObject.Track, frame));
        return new Gta6Placement(start.Position + now.Offset - then.Offset, Quaternion.Normalize(start.Turn * Quaternion.Conjugate(then.Rotation) * now.Rotation));
    }

    // How far below its origin a turned model reaches.
    static float Lowest(Gta6SceneModel model, Quaternion turn) => Enumerable.Range(0, 8).Min(corner => Vector3.Transform(new Vector3(
        (corner & 1) == 0 ? model.Low.X : model.High.X, (corner & 2) == 0 ? model.Low.Y : model.High.Y, (corner & 4) == 0 ? model.Low.Z : model.High.Z), turn).Z);

    /// <summary>A ped's place at a frame, which its root's keys move it from: where it stands, or its seat.</summary>
    public Gta6Placement Place(Gta6ScenePed ped, float frame) => Place(ped, frame, null);

    Gta6Placement Place(Gta6ScenePed ped, float frame, Asked? asked) => ped.SeatOf is { } name && project.Object(name) is { } thing
        ? Place(thing, frame, asked).Apply(SpotOf(thing, ped.Seat!, frame)) : ped.Standing with { Position = ped.At + new Vector3(0, 0, Ground + assets.Skeleton(ped.Female).Stands) };

    /// <summary>An effect's place at a frame.</summary>
    public Gta6Placement Place(Gta6SceneEffect effect, float frame) => Place(effect, frame, null);

    Gta6Placement Place(Gta6SceneEffect effect, float frame, Asked? asked) => effect.On == null ? effect.Placed with { Position = effect.At + OnGround }
        : Spot(effect.On, effect.Spot, frame, asked).Apply(effect.Placed);

    /// <summary>What a camera sees at a frame, in the scene.</summary>
    public Gta6CameraView View(Gta6SceneCamera camera, float frame) => View(camera, frame, null);

    Gta6CameraView View(Gta6SceneCamera camera, float frame, Asked? asked)
    {
        var view = camera.View(frame);
        return camera.On == null ? view : view with { Place = Carrier(camera, frame, asked).Apply(view.Place) };
    }

    /// <summary>
    /// What takes a camera's own places into the scene at a frame; for one that goes with nothing they are there already. Else they are along the
    /// sides of the ped or thing it goes with. On a bone or spot it is fixed to that and turns every way with it. With the whole of it, it goes
    /// along and turns as that is headed: its horizon stays level, however a plane banks or a body leans.
    /// </summary>
    public Gta6Placement Carrier(Gta6SceneCamera camera, float frame) => Carrier(camera, frame, null);

    Gta6Placement Carrier(Gta6SceneCamera camera, float frame, Asked? asked)
    {
        if (camera.On is not { } on)
            return Gta6Placement.None;
        Gta6Placement place;
        if (camera.Spot is { } spot)
        {
            // The bones' own axes lie all ways: at rest they are taken as the body's.
            place = Spot(on, spot, frame, asked);
            place = place with { Turn = Quaternion.Normalize(place.Turn * Quaternion.Conjugate(RestTurn(on, spot))) };
        }
        else
            place = Level(project.Ped(on) is { } ped ? at => Way(ped, at, asked) : at => Spot(on, null, at, asked), frame);
        // Its height counts from there, and in the scene from the ground.
        return place with { Position = place.Apply(-OnGround) };
    }

    // How a bone or spot is turned at rest in the ped or thing it is of.
    Quaternion RestTurn(string on, string spot)
    {
        if (project.Object(on) is { } thing)
            return assets.Model(thing).Spots[spot].Turn;
        var skeleton = assets.Skeleton(project.Ped(on)!.Female);
        return Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation).World[Array.IndexOf(skeleton.Bones, spot)];
    }

    /// <summary>
    /// Has a camera go with a ped or thing, or a bone or spot of it, or with nothing. It goes on to see the same at its keys, or at the
    /// start when none move it.
    /// </summary>
    public void GoWith(Gta6SceneCamera camera, string? on, string? spot)
    {
        var keyed = camera.Keys.TryGetValue(camera.MovingBone, out var track) ? track.Select(key => (Frame: key.Key, key.Value.Ease, View(camera, key.Key).Place)).ToArray() : [];
        var start = View(camera, 0).Place;
        (camera.On, camera.Spot) = (on, spot);
        camera.Stand(Carrier(camera, 0).Undo(start));
        foreach (var (frame, ease, place) in keyed)
            camera.KeyPlace(frame, Carrier(camera, frame).Undo(place), ease);
    }

    // Where a ped has come by its keys: up and down only when it climbs, not with each step, and turned as the whole of it has.
    Gta6Placement Way(Gta6ScenePed ped, float frame, Asked? asked)
    {
        var (start, now) = (ped.Sample(Gta6ScenePed.RootBone, 0).Offset, ped.Sample(Gta6ScenePed.RootBone, frame).Offset);
        return Place(ped, frame, asked).Apply(new Gta6Placement((now - start) with { Z = ped.Climbs ? now.Z : 0 }, ped.TurnedBy(assets.Skeleton(ped.Female), frame)));
    }

    // A place with the heading alone. What is turned over keeps the one it had before.
    static Gta6Placement Level(Func<float, Gta6Placement> placeAt, float frame)
    {
        float? heading = null;
        for (float at = frame; heading == null && at >= 0; at--)
            heading = Gta6MoverTravel.Heading(placeAt(at).Turn);
        return placeAt(frame) with { Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading ?? 0) };
    }

    /// <summary>The frame an effect is stopped at, the last one if not before; null for one that ends by itself, which the game can't stop.</summary>
    public int? StopFrame(Gta6SceneEffect effect) => assets.Made(effect).Effect.Loops ? Math.Min(effect.To ?? project.LastFrame, project.LastFrame) : null;

    /// <summary>What to look at to see a part of the scene, or a bone or spot of it: a ped's chest and an object's middle for the whole of one.</summary>
    public Vector3 Middle(Gta6ScenePart part, string? spot, float frame) => Middle(part, spot, frame, null);

    Vector3 Middle(Gta6ScenePart part, string? spot, float frame, Asked? asked) => part switch
    {
        Gta6SceneEffect effect => Place(effect, frame, asked).Position,
        Gta6SceneCamera camera => View(camera, frame, asked).Place.Position,
        Gta6SceneObject thing when spot == null => Place(thing, frame, asked).Apply((assets.Model(thing).Low + assets.Model(thing).High) / 2),
        Gta6ScenePed when spot == null => Spot(part.Name, "SKEL_Spine4", frame, asked).Position,
        _ => Spot(part.Name, spot, frame, asked).Position,
    };

    /// <summary>Where a ped's look goes: to another one's eyes, the middle of a thing, a bone or part of either, or a point.</summary>
    internal Vector3 LookedAt(Gta6Look look, float frame) => LookedAt(look, frame, null);

    Vector3 LookedAt(Gta6Look look, float frame, Asked? asked) => look.On == null ? look.Point
        : project.Ped(look.On) is { } ped && look.Spot is null or Gta6HeadLook.Head ? Gta6HeadLook.EyesOf(assets.Skeleton(ped.Female), Spot(ped.Name, Gta6HeadLook.Head, frame, asked))
        : Middle(project.Part(look.On)!, look.Spot, frame, asked);

    Gta6Placement SpotOf(Gta6SceneObject thing, string spot, float frame) => assets.Model(thing).SpotOf(thing, spot, frame)
        ?? throw new ArgumentException($"{thing.Name} has no \"{spot}\"." + (assets.Model(thing).Spots.Count == 0 ? "" : " anim-spots lists what it has."));

    /// <summary>Poses a ped in local transforms, in its own space: its place in the scene is <see cref="Place(Gta6ScenePed, float)"/>.</summary>
    public void Pose(Gta6ScenePed ped, float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose) => Pose(ped, frame, pose, null);

    void Pose(Gta6ScenePed ped, float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose, Asked? asked)
    {
        var skeleton = assets.Skeleton(ped.Female);
        ped.Pose(skeleton, frame, pose);
        // Asked because of where it looks itself, it doesn't look: it may look at something in its own hand, or at one who looks at it.
        var looks = Asked.Has(asked, ped.Name) ? [] : ped.Looks;
        asked = new Asked(ped.Name, asked);
        foreach (var look in looks)
            if (look.Weight(frame) is > 0 and var strength)
                Gta6HeadLook.Apply(skeleton, Place(ped, frame, asked).Undo(LookedAt(look, frame, asked)), strength, pose);
        var playing = meanwhile != null && ped.SeatOf == null && project.Play.Bones is { } part ? skeleton.Carried(part) : null;
        if (playing != null)
        {
            var walking = RestPose(skeleton);
            meanwhile!(ped.Female).PoseOnTheSpot(frame, walking);
            for (int bone = 0; bone < pose.Length; bone++)
                pose[bone] = playing.Contains(skeleton.Bones[bone]) ? pose[bone] : walking[bone];
        }
        CloseOnWeapons(ped, frame, skeleton, playing, pose);
        foreach (var hold in ped.Holds.Where(hold => playing?.Contains(hold.Limb) != false))
        {
            float weight = hold.Weight(frame);
            // One that is asked because of where this ped is can't tell where it is: a hand's hold on a rifle that the other
            // hand has doesn't count for where the rifle is, nor do two hands held on each other come to an end.
            if (weight <= 0 || Asked.Has(asked, hold.On) || !Gta6LimbReach.Has(skeleton, hold.Limb))
                continue;
            var spot = Spot(hold.On, hold.Spot, frame, asked);
            var place = Place(ped, frame, asked);
            Gta6LimbReach.Apply(skeleton, hold.Limb, place.Undo(spot.Apply(hold.Point)),
                hold.Turn is { } turn ? Quaternion.Normalize(Quaternion.Conjugate(place.Turn) * spot.Turn * turn) : null, weight, pose);
        }
        foreach (var (hand, hold) in project.ShapedHands(ped).Where(shaped => playing?.Contains(shaped.Hand) != false))
            if (hold.Closed(frame) is > 0 and var closed)
                hold.HandPose!.Apply(skeleton, hand, closed, pose);
    }

    /// <summary>Puts a pose in local transforms at its place in the scene, by the bones that hang on no other. What is drawn on it has the size of the ped then.</summary>
    public static void Stand(Gta6Placement place, Gta6TargetSkeleton skeleton, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        for (int i = 0; i < pose.Length; i++)
            if (skeleton.Parents[i] < 0)
                pose[i] = (place.Apply(pose[i].Translation), Quaternion.Normalize(place.Turn * pose[i].Rotation), pose[i].Scale * skeleton.Size);
            else
                pose[i].Translation /= skeleton.Size;
    }

    /// <summary>The place and turn of a part of the scene at a frame, or of a bone of it; of the scene itself without a part.</summary>
    public Gta6Placement Spot(string? on, string? spot, float frame) => Spot(on, spot, frame, null);

    Gta6Placement Spot(string? on, string? spot, float frame, Asked? asked)
    {
        if (on == null)
            return Gta6Placement.None;
        if (project.Object(on) is { } thing)
            return spot == null ? Place(thing, frame, asked) : Place(thing, frame, asked).Apply(SpotOf(thing, spot, frame));
        var ped = project.Ped(on) ?? throw new ArgumentException($"The scene has no \"{on}\".");
        if (spot == null)
            return Place(ped, frame, asked);
        var (rotation, position) = Bones(ped, frame, asked);
        int bone = Array.IndexOf(assets.Skeleton(ped.Female).Bones, spot);
        return bone >= 0 ? new Gta6Placement(position[bone], rotation[bone]) : throw new ArgumentException($"{on} has no bone \"{spot}\".");
    }

    /// <summary>Every bone's rotation and position in the scene at a frame.</summary>
    public (Quaternion[] Rotation, Vector3[] Position) Bones(Gta6ScenePed ped, float frame) => Bones(ped, frame, null);

    (Quaternion[] Rotation, Vector3[] Position) Bones(Gta6ScenePed ped, float frame, Asked? asked)
    {
        var skeleton = assets.Skeleton(ped.Female);
        var pose = RestPose(skeleton);
        Pose(ped, frame, pose, asked);
        var (rotation, position) = Gta6AnimationRetarget.Forward(skeleton.Parents, [.. pose.Select(bone => bone.Rotation)], [.. pose.Select(bone => bone.Translation)]);
        var place = Place(ped, frame, asked);
        return ([.. rotation.Select(turn => Quaternion.Normalize(place.Turn * turn))], [.. position.Select(place.Apply)]);
    }

    internal static (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] RestPose(Gta6TargetSkeleton skeleton) =>
        [.. skeleton.RestRotation.Zip(skeleton.RestTranslation, (rotation, translation) => (translation, rotation, Vector3.One))];

    /// <summary>The turn that takes a bone's own axes at a frame to directions of the ped or object it is of; a camera's to those of the scene, or of what it goes with.</summary>
    /// <param name="bone">One of <see cref="Gta6SceneAssets.Bones"/>.</param>
    public Quaternion Axes(Gta6ScenePart part, string bone, float frame)
    {
        if (part is Gta6SceneCamera camera)
            return camera.View(frame).Place.Turn;
        if (part is Gta6SceneObject thing)
            return bone is Gta6SceneObject.Track or Gta6SceneObject.Shot ? thing.Sample(Gta6SceneObject.Track, frame).Rotation : assets.Model(thing).Parts.Axes(thing, bone, frame);
        var ped = (Gta6ScenePed)part;
        return Quaternion.Normalize(Quaternion.Conjugate(Place(ped, frame).Turn) * Bones(ped, frame).Rotation[Array.IndexOf(assets.Skeleton(ped.Female).Bones, bone)]);
    }

    /// <summary>
    /// The turn from rest that points a bone in a direction of the ped's, the shortest way from where it points at the frame.
    /// A bone points to the bones it carries.
    /// </summary>
    public Quaternion Aim(Gta6ScenePed ped, string bone, int frame, Vector3 direction)
    {
        var skeleton = assets.Skeleton(ped.Female);
        int index = Array.IndexOf(skeleton.Bones, bone);
        var pose = RestPose(skeleton);
        ped.Pose(skeleton, frame, pose);
        var (rotation, position) = Gta6AnimationRetarget.Forward(skeleton.Parents, [.. pose.Select(b => b.Rotation)], [.. pose.Select(b => b.Translation)]);
        var carried = Enumerable.Range(0, position.Length).Where(i => skeleton.Parents[i] == index && Gta6ScenePed.IsPosable(skeleton.Bones[i])).Select(i => position[i] - position[index]).ToArray();
        var points = carried.Aggregate(Vector3.Zero, (sum, offset) => sum + offset);
        if (points.Length() < 0.01f * Math.Max(1, carried.Length))
            throw new ArgumentException($"{Gta6AnimationEdit.ShortName(bone)} points nowhere in particular: turn it instead.");
        // The turn is made in the ped's space; the key's is made after the bone's rest rotation, in the bone's own.
        var world = rotation[index];
        return Quaternion.Normalize(ped.Sample(skeleton, bone, frame).Rotation * Quaternion.Conjugate(world) * Gta6LimbReach.Turn(Vector3.Normalize(points), direction) * world);
    }

    /// <summary>Keys an arm or leg at a frame so that its hand or foot comes to a point of the scene.</summary>
    /// <param name="turn">How the hand or foot is turned in the scene; without it a hand goes along with its forearm, and a foot stays as it is turned.</param>
    public void Reach(Gta6ScenePed ped, string limb, int frame, Vector3 point, Gta6KeyEase? ease = null, Quaternion? turn = null)
    {
        var skeleton = assets.Skeleton(ped.Female);
        var pose = RestPose(skeleton);
        ped.Pose(skeleton, frame, pose);
        var before = pose.ToArray();
        var place = Place(ped, frame);
        Gta6LimbReach.Apply(skeleton, limb, place.Undo(point), turn is { } wanted ? Quaternion.Conjugate(place.Turn) * wanted : null, 1, pose);
        for (int i = 0; i < pose.Length; i++)
            if (pose[i].Rotation != before[i].Rotation || skeleton.Bones[i] == limb)
            {
                var key = ped.Sample(skeleton.Bones[i], frame);
                ped.SetKey(new Gta6KeyPlace(skeleton.Bones[i], frame), key with { Rotation = Quaternion.Conjugate(skeleton.RestRotation[i]) * pose[i].Rotation, Ease = ease ?? key.Ease });
            }
    }

    /// <summary>How a hand is turned when its fingers point one way and its thumb is on the side of another: its bone has X along the fingers and Y to the thumb's side, in both hands.</summary>
    public static Quaternion HandTurn(Vector3 fingers, Vector3 thumb)
    {
        var x = Vector3.Normalize(fingers);
        var z = Vector3.Normalize(Vector3.Cross(x, thumb));
        var y = Vector3.Cross(z, x);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }

    /// <summary>
    /// A hold that keeps a hand or foot where it is at the hold's first frame, relative to a part of the scene (or a bone of it).
    /// </summary>
    public Gta6LimbHold HoldHere(Gta6ScenePed ped, string limb, int from, int to, string? on, string? spot)
    {
        var (rotation, position) = Bones(ped, from);
        int bone = Array.IndexOf(assets.Skeleton(ped.Female).Bones, limb);
        var place = Spot(on, spot, from);
        return new Gta6LimbHold(limb, from, to, on, spot, place.Undo(position[bone]), Quaternion.Normalize(Quaternion.Conjugate(place.Turn) * rotation[bone]));
    }

    // Where in a hand the game's bones for what it holds are (PH_R_Hand, WH_R_Hand and the left's), turned as the hand is.
    internal static readonly Vector3 Palm = new(0.075f, 0, 0);

    /// <summary>
    /// How an object is put on a bone or at a place when nothing else is said: in a hand as the game attaches things to it, a
    /// weapon by its grip and others by their origin; on another object or in the scene as that is turned.
    /// </summary>
    public Gta6Placement Grip(Gta6SceneObject thing, string? on, string? spot)
    {
        if (on == null || project.Ped(on) == null)
            return Gta6Placement.None;
        var model = assets.Model(thing);
        if (model.Weapon is { } weapon && Gta6HandPose.IsHand(spot))
            return InHand(model, weapon, project.Ped(on)!, spot!);
        var held = model.Spots.GetValueOrDefault(Gta6SceneWeapon.FirstSpot, Gta6Placement.None);
        // The bone has what it holds in the game's model space.
        var turn = thing.Kind == Gta6ObjectKind.Box ? Quaternion.Identity : Quaternion.Conjugate(held.Turn * Gta6SceneModel.Facing);
        return new Gta6Placement((spot != null && spot.EndsWith("_Hand", StringComparison.Ordinal) ? Palm : Vector3.Zero) - Vector3.Transform(held.Position, turn), turn);
    }

    /// <summary>
    /// Says so when objects are held on each other in a ring, which none of them could be placed in, or something is in a seat, on a bone or on a spot
    /// that isn't there: neither can be posed.
    /// </summary>
    public void Check()
    {
        foreach (var thing in project.Objects)
            foreach (var hold in thing.Holds)
            {
                Place(thing, hold.From);
                Place(thing, hold.To);
            }
        foreach (var ped in project.Peds)
        {
            Place(ped, 0);
            foreach (var hold in ped.Holds)
                Spot(hold.On, hold.Spot, hold.From);
            foreach (var look in ped.Looks)
                LookedAt(look, look.From);
        }
        foreach (var part in project.Parts.OfType<Gta6TurnedPart>())
            Spot(part.On, part.Spot, 0);
    }

    /// <summary>A hold that keeps an object as it is at the hold's first frame, relative to a part of the scene (or a bone of it).</summary>
    public Gta6ObjectHold HoldHere(Gta6SceneObject thing, int from, int to, string? on, string? spot)
    {
        var (point, turn) = Spot(on, spot, from).Undo(Place(thing, from));
        return new Gta6ObjectHold(from, to, on, spot, point, turn);
    }

    /// <summary>
    /// How the peds walk while only a part of them plays the animation: a scene made with it shows them as the game does.
    /// </summary>
    public static Func<bool, Gta6ClipPoses> Walking(Gta6SceneAssets assets, float framesPerSecond)
    {
        var walks = new Dictionary<bool, Gta6ClipPoses>();
        return female => walks.TryGetValue(female, out var walk) ? walk : walks[female] = Gta6ClipPoses.Read(Gta6ClipLibrary.Choose(
            (assets.Clips ?? throw new ArgumentException("There are no clips to walk with here."))(Gta6ClipLibrary.Walk(female), female), Gta6ClipLibrary.Ahead), assets.Skeleton(female), framesPerSecond);
    }

    /// <summary>
    /// The scene's clips for the game: one for each ped that does something, every frame posed, the root's travel given to the
    /// mover; then one for each of the game's objects that does. The movers are all given from the scene's middle on the ground, as in the game's
    /// clips of several peds. Its play call doesn't count them from there: it is given each one's own place (<see cref="Gta6SceneFile"/>).
    /// </summary>
    public IReadOnlyList<(Gta6ScenePart Part, Gta6ClipSource Clip)> ToClips() =>
    [
        .. project.Peds.Where(project.PlaysClip).Select(ped => ((Gta6ScenePart)ped, ToClip(ped))),
        .. project.Objects.Where(thing => thing.PlaysClip).Select(thing => ((Gta6ScenePart)thing, Gta6ObjectClip.Create(project, thing, assets.Model(thing).Parts,
            [.. Enumerable.Range(0, project.LastFrame + 1).Select(frame => OverGround(Place(thing, frame)).InGame)]))),
    ];

    /// <summary>
    /// Where the game has the ped itself when the animation begins, as <see cref="Gta6ScenePed.Standing"/>: one that climbs is as high as its feet
    /// are then. One that comes down from the air would end below the ground by as much otherwise, and fall on from there.
    /// </summary>
    internal Gta6Placement Begins(Gta6ScenePed ped)
    {
        if (!ped.Climbs || ped.SeatOf != null)
            return ped.Standing;
        var skeleton = assets.Skeleton(ped.Female);
        var still = Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation).Position;
        float over = skeleton.Lowest(Bones(ped, 0).Position) - Place(ped, 0).Position.Z - skeleton.Lowest(still);
        return ped.Standing with { Position = ped.At + new Vector3(0, 0, over) };
    }

    // The same place measured from the ground instead of from a standing ped's origin.
    static Gta6Placement OverGround(Gta6Placement place) => place with { Position = place.Position - OnGround };

    Gta6ClipSource ToClip(Gta6ScenePed ped)
    {
        var skeleton = assets.Skeleton(ped.Female);
        int frames = project.LastFrame + 1, root = skeleton.Root;
        var rootRotation = new Quaternion[frames];
        var rootPosition = new Vector3[frames];
        var held = ped.Holds.Count > 0;
        var shaped = skeleton.Carried(project.ShapedHands(ped).Select(hold => hold.Hand));
        var local = new Quaternion[]?[skeleton.Bones.Length];
        for (int i = 0; i < local.Length; i++)
            if (i != root && ((held || shaped.Contains(skeleton.Bones[i])) && Gta6ScenePed.IsPosable(skeleton.Bones[i]) || ped.Looks.Count > 0 && Gta6HeadLook.Bones.Contains(skeleton.Bones[i]) || ped.Keys.ContainsKey(skeleton.Bones[i])))
                local[i] = new Quaternion[frames];
        foreach (string finger in FingersOnWeapons(ped))
            local[Array.IndexOf(skeleton.Bones, finger)] ??= new Quaternion[frames];
        var pose = RestPose(skeleton);
        var begins = Begins(ped);
        for (int f = 0; f < frames; f++)
        {
            Pose(ped, f, pose);
            rootRotation[f] = pose[root].Rotation;
            rootPosition[f] = pose[root].Translation - (begins.Position - ped.At);
            for (int i = 0; i < local.Length; i++)
                if (local[i] is { } track)
                    track[f] = pose[i].Rotation;
        }
        Gta6PedClip.FaceForward(rootRotation, rootPosition);
        var clip = Gta6PedClip.Create(project.ClipName(ped), project.FramesPerSecond, skeleton, rootRotation, rootPosition, local,
            ped.SeatOf != null ? Gta6ClipTravel.Seat : ped.Climbs ? Gta6ClipTravel.Climb : Gta6ClipTravel.Mover, ped.SeatOf != null ? null : begins.InGame);
        return project.FootSteps && ped is { SeatOf: null, Climbs: false } ? clip with { Steps = Gta6FootSteps.Detect(clip, skeleton) } : clip;
    }
}
