using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// The hands that have weapons, and what comes of the shots.
public sealed partial class Gta6Scene
{
    // How far a weapon can be from where its grip is in the hand, in metres, and how far be turned, in degrees, with the fingers still round it.
    const float GripReach = 0.04f, GripTurn = 25;

    // A ped's hand on one of a weapon's grips. It is the second one that is on the weapon while another one has it.
    readonly record struct Grasp(string Hand, Gta6SceneObject Thing, Gta6SceneWeapon Weapon, Gta6Hold Hold)
    {
        public bool IsSecond => Hold is Gta6LimbHold;
    }

    // A weapon that is held otherwise than by a grip leaves the fingers as their keys have them.
    IEnumerable<Grasp> Grasps(Gta6ScenePed ped) =>
        from thing in project.Objects
        where thing.Kind == Gta6ObjectKind.Weapon
        let weapon = assets.Model(thing).Weapon
        where weapon != null
        from grasp in thing.Holds.Where(hold => hold.On == ped.Name && Gta6HandPose.IsHand(hold.Spot) && IsNear(Grip(thing, hold.On, hold.Spot), hold.Point, hold.Turn)).Select(hold => new Grasp(hold.Spot!, thing, weapon, hold))
            .Concat(ped.Holds.Where(hold => hold.On == thing.Name && hold.Spot == Gta6SceneWeapon.SecondSpot && SecondGrip(thing, ped, hold.Limb) is { } grip && IsNear(grip, hold.Point, hold.Turn)).Select(hold => new Grasp(hold.Limb, thing, weapon, hold)))
        select grasp;

    static bool IsNear(Gta6Placement grip, Vector3 point, Quaternion? turn) => Vector3.Distance(grip.Position, point) < GripReach &&
        (turn is not { } turned || 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(grip.Turn, turned)))) * 180 / MathF.PI < GripTurn);

    void CloseOnWeapons(Gta6ScenePed ped, float frame, Gta6TargetSkeleton skeleton, IReadOnlySet<string>? playing, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        foreach (var grasp in Grasps(ped).Where(grasp => playing?.Contains(grasp.Hand) != false))
            if (grasp.Hold.Closed(frame) is > 0 and var closed)
                foreach (var (finger, turn) in grasp.Weapon.Grip(assets, ped.Female, grasp.Hand, grasp.IsSecond).Fingers)
                {
                    int bone = Array.IndexOf(skeleton.Bones, finger);
                    pose[bone].Rotation = Quaternion.Slerp(pose[bone].Rotation, turn, closed);
                }
    }

    /// <summary>Reads what the scene's weapons need of the game beside their models, which takes a moment the first time: who shows the scene does it before.</summary>
    public void ReadWeapons()
    {
        foreach (var thing in project.Objects)
            assets.Model(thing).Weapon?.Read(assets);
    }

    IEnumerable<string> FingersOnWeapons(Gta6ScenePed ped) => Grasps(ped).SelectMany(grasp => grasp.Weapon.Grip(assets, ped.Female, grasp.Hand, grasp.IsSecond).Fingers.Keys).Distinct();

    /// <summary>The weapon that a hand of a ped's is closed round at a frame as the game has its fingers there, so that keys for them do nothing; null when there is none.</summary>
    /// <param name="until">The last frame it is.</param>
    public Gta6SceneObject? WeaponIn(Gta6ScenePed ped, string hand, int frame, out int until)
    {
        var grasp = Grasps(ped).FirstOrDefault(grasp => grasp.Hand == hand && grasp.Hold.Closed(frame) >= 1);
        until = grasp.Hold?.To ?? frame;
        return grasp.Thing;
    }

    // One of a weapon's places for a hand, turned as the weapon's own bone there is. The game's weapons have the first one for a right hand and the second one for
    // a left hand. The other hand is there as a mirror along the barrel shows it, which goes along X: so its thumb is on the same side.
    static Gta6Placement ForHand(Gta6Placement spot, bool isOther) =>
        isOther ? new(spot.Position with { Y = -spot.Position.Y }, new Quaternion(0, 1, 0, 0) * spot.Turn) : spot with { Turn = spot.Turn * Gta6SceneModel.Facing };

    // How a weapon is in a ped's hand that has it by its grip.
    Gta6Placement InHand(Gta6SceneModel model, Gta6SceneWeapon weapon, Gta6ScenePed ped, string hand) =>
        weapon.Grip(assets, ped.Female, hand, false).Place.Apply(ForHand(model.Spots.GetValueOrDefault(Gta6SceneWeapon.FirstSpot, Gta6Placement.None), hand == Gta6HandPose.LeftHand).Undo(Gta6Placement.None));

    // How a ped's hand is on the place that a weapon has for the second one, from there; null for one that has none.
    Gta6Placement? SecondGrip(Gta6SceneObject thing, Gta6ScenePed ped, string hand) =>
        Gta6HandPose.IsHand(hand) && assets.Model(thing) is { Weapon: { } weapon } model && model.Spots.TryGetValue(Gta6SceneWeapon.SecondSpot, out var spot)
            ? spot.Undo(ForHand(spot, hand == Gta6HandPose.RightHand).Apply(weapon.Grip(assets, ped.Female, hand, true).Place.Undo(Gta6Placement.None))) : null;

    /// <summary>Where the grip of the weapon that a ped's hand has at a frame is from the hand, turned as the weapon's own bone there; null when it has none.</summary>
    internal Gta6Placement? GripIn(Gta6ScenePed ped, string hand, int frame) =>
        (from thing in project.Objects
         where thing.Kind == Gta6ObjectKind.Weapon && assets.Model(thing).Spots.ContainsKey(Gta6SceneWeapon.FirstSpot)
         let hold = thing.HoldAt(frame)
         where hold != null && (hold.On, hold.Spot) == (ped.Name, hand)
         select (Gta6Placement?)new Gta6Placement(hold.Point, hold.Turn).Apply(ForHand(assets.Model(thing).Spots[Gta6SceneWeapon.FirstSpot], hand == Gta6HandPose.LeftHand))).FirstOrDefault();

    /// <summary>
    /// Notes what is held by its grip, for a change of a model or a ped, whose hands are others: what it returns puts all of that on the grips there are then.
    /// </summary>
    internal Action KeepGrips()
    {
        static bool Is(Gta6Placement grip, Vector3 point, Quaternion? turn) =>
            Vector3.Distance(grip.Position, point) < 1e-3f && turn is { } turned && MathF.Abs(Quaternion.Dot(grip.Turn, turned)) > 0.9999f;
        Gta6SceneObject? On(Gta6LimbHold hold) => hold.Spot == Gta6SceneWeapon.SecondSpot && hold.On != null ? project.Object(hold.On) : null;
        var things = (from thing in project.Objects from hold in thing.Holds where Is(Grip(thing, hold.On, hold.Spot), hold.Point, hold.Turn) select hold).ToHashSet<Gta6Hold>(ReferenceEqualityComparer.Instance);
        var hands = (from ped in project.Peds from hold in ped.Holds where On(hold) is { } thing && SecondGrip(thing, ped, hold.Limb) is { } grip && Is(grip, hold.Point, hold.Turn) select hold)
            .ToHashSet<Gta6Hold>(ReferenceEqualityComparer.Instance);
        return () =>
        {
            foreach (var thing in project.Objects)
                thing.ChangeHolds(hold => things.Contains(hold) && Grip(thing, hold.On, hold.Spot) is var grip ? hold with { Point = grip.Position, Turn = grip.Turn } : hold);
            foreach (var ped in project.Peds)
                for (int i = 0; i < ped.Holds.Count; i++)
                    if (ped.Holds[i] is var hold && hands.Contains(hold) && SecondGrip(On(hold)!, ped, hold.Limb) is { } grip)
                        ped.Holds[i] = hold with { Point = grip.Position, Turn = grip.Turn };
        };
    }

    /// <summary>A hold that puts a hand where the game has the second one on a weapon that another hand has; null when it isn't so.</summary>
    /// <param name="spot">The bone of the weapon it is to be on; null for the one that is made for it.</param>
    internal Gta6LimbHold? HoldSecond(Gta6ScenePed ped, string limb, int from, int to, Gta6ScenePart? on, string? spot) =>
        spot is null or Gta6SceneWeapon.SecondSpot && on is Gta6SceneObject { Kind: Gta6ObjectKind.Weapon } thing && thing.HoldAt(from) is { } held && Gta6HandPose.IsHand(held.Spot) &&
        (held.On, held.Spot) != (ped.Name, limb) && SecondGrip(thing, ped, limb) is { } place ? new Gta6LimbHold(limb, from, to, thing.Name, Gta6SceneWeapon.SecondSpot, place.Position, place.Turn) : null;

    /// <summary>Whether there are effects to show: the scene's own, or the flashes of its shots.</summary>
    public bool HasEffects => project.Effects.Count > 0 || Flashes().Any();

    /// <summary>The flashes of the scene's shots, as effects on the weapons; none where there are no effects to play.</summary>
    internal IEnumerable<Gta6SceneEffect> Flashes() => assets.Effects == null ? [] :
        from thing in project.Objects
        where thing.Shots.Count > 0
        let weapon = assets.Model(thing).Weapon
        where weapon is { Shoots: true }
        from shot in thing.Shots
        where shot.Frame <= project.LastFrame
        select new Gta6SceneEffect
        {
            Name = thing.Name, Particles = new Gta6ParticleProject { Dictionary = Gta6SceneWeapon.Flashes, Effect = weapon.Flash! }, IsOwn = false, From = shot.Frame, On = thing.Name, At = weapon.Muzzle!.Value,
        };

    /// <summary>
    /// Keys the arm of the ped that has a weapon so that each shot pushes the hand back and turns the muzzle up, and it comes back to where the
    /// keys have it.
    /// </summary>
    /// <param name="shots">The frames of the shots, in order.</param>
    /// <returns>The ped; null when none has the weapon in a hand at the first of them.</returns>
    internal Gta6ScenePed? Recoil(Gta6SceneObject weapon, IReadOnlyList<int> shots)
    {
        const float PushedAfter = 0.03f, BackAfter = 0.22f;
        if (weapon.HoldAt(shots[0]) is not { On: { } name, Spot: { } hand } || !Gta6HandPose.IsHand(hand) || project.Ped(name) is not { } ped || assets.Model(weapon).Weapon is not { } data)
            return null;
        int pushed = Math.Max(1, (int)MathF.Round(PushedAfter * project.FramesPerSecond)), back = pushed + Math.Max(1, (int)MathF.Round(BackAfter * project.FramesPerSecond));
        int bone = Array.IndexOf(assets.Skeleton(ped.Female).Bones, hand);
        string[] arm = [hand.Replace("Hand", "UpperArm"), hand.Replace("Hand", "Forearm"), hand];
        // As the keys have it without the shots.
        var before = project.Clone();
        var (still, aimed) = (before.Ped(name)!, new Gta6Scene(before, assets));
        void Key(int frame, Gta6KeyEase? ease)
        {
            foreach (string part in arm)
                ped.SetKey(new Gta6KeyPlace(part, frame), still.Sample(part, frame) is var key && ease is { } wanted ? key with { Ease = wanted } : key);
        }
        for (int i = 0; i < shots.Count; i++)
        {
            int shot = shots[i], next = i + 1 < shots.Count ? shots[i + 1] : int.MaxValue;
            ped.RemoveKeys(arm.Where(ped.Keys.ContainsKey).SelectMany(part => ped.Keys[part].Keys.Where(frame => frame > shot && frame < Math.Min(shot + back, next)).Select(frame => new Gta6KeyPlace(part, frame))).ToArray());
            Key(shot, Gta6KeyEase.Linear);
            if (shot + pushed < next)
            {
                Key(shot + pushed, Gta6KeyEase.Smooth);
                var (rotation, position) = aimed.Bones(still, shot + pushed);
                var way = Vector3.Transform(-Vector3.UnitX, aimed.Place(before.Object(weapon.Name)!, shot + pushed).Turn);
                var across = Vector3.Cross(way, Vector3.UnitZ);
                var up = across.LengthSquared() < 1e-4f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(across), data.Recoil.Degrees * MathF.PI / 180);
                Reach(ped, hand, shot + pushed, position[bone] - way * data.Recoil.Back + new Vector3(0, 0, data.Recoil.Up), Gta6KeyEase.Smooth, up * rotation[bone]);
            }
            if (shot + back < next)
                Key(shot + back, null);
        }
        return ped;
    }
}
