using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Swaps left and right in what a ped does from one frame to another, as a mirror in its middle shows it: its keys, what its hands and
/// feet hold on, what it has in its hands, the points it looks at, and what others hold of it or look at. What is before and after stays: beside the mirrored frames the ped
/// goes over to them and back.
/// </summary>
sealed class Gta6Mirror
{
    // The frames it takes to go over where no key leads there: as many as a hand takes to come to what it holds.
    const int GoesOver = Gta6LimbHold.Ease;

    readonly Gta6AnimationProject project;
    readonly Gta6ScenePed ped, was;
    readonly Gta6Scene before;
    readonly Gta6TargetSkeleton skeleton;
    // How the bones are turned at rest, in the ped's space.
    readonly Quaternion[] rest;
    readonly int from, to;
    // Whether it is a single pose, which the ped goes over to from the pose keyed before and from which on to the next.
    readonly bool isPose;
    // Where the mirror stands in the ped's space: in its middle as it has come to stand and turned by the first frame.
    readonly Gta6Placement middle;

    Gta6Mirror(Gta6AnimationProject project, Gta6ScenePed ped, int from, int to, bool isPose, Gta6SceneAssets assets)
    {
        // Up to the last frame, that is all there is: a key can be later than that.
        (this.project, this.ped, this.from, this.to, this.isPose) = (project, ped, from, to < project.LastFrame ? to : int.MaxValue, isPose);
        before = new Gta6Scene(project.Clone(), assets);
        was = before.Project.Ped(ped.Name)!;
        skeleton = assets.Skeleton(ped.Female);
        rest = Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation).World;
        var turned = was.TurnedBy(skeleton, from);
        var aside = Vector3.Transform(Vector3.UnitX, turned);
        float off = Vector3.Dot(was.Sample(Gta6ScenePed.RootBone, from).Offset - Vector3.Transform(was.Sample(Gta6ScenePed.RootBone, 0).Offset, turned), aside);
        // Less is the sway of its hips.
        middle = new Gta6Placement(MathF.Abs(off) < Gta6MoverTravel.LeastTravel ? Vector3.Zero : aside * off, turned);
    }

    public static void Apply(Gta6AnimationProject project, Gta6ScenePed ped, int from, int to, Gta6SceneAssets assets) => new Gta6Mirror(project, ped, from, to, false, assets).Swap();

    /// <summary>Swaps the pose at a frame. As with a key, it is the ped's from the start on when it has no key before, and to the end when none after.</summary>
    public static void ApplyPose(Gta6AnimationProject project, Gta6ScenePed ped, int frame, Gta6SceneAssets assets)
    {
        int[] keyed = [.. ped.Keys.Values.SelectMany(track => track.Keys)];
        new Gta6Mirror(project, ped, keyed.Any(other => other < frame) ? frame : 0, keyed.Any(other => other > frame) ? frame : project.LastFrame, true, assets).Swap();
    }

    void Swap()
    {
        SwapKeys();
        SwapHolds();
        SwapLooks();
        SwapCarried();
    }

    /// <summary>The bone on the other side; the same one for a bone in the middle.</summary>
    public static string Opposite(string bone) => bone.Contains("_L_", StringComparison.Ordinal) ? bone.Replace("_L_", "_R_") : bone.Replace("_R_", "_L_");

    // ------------------------------------------------------------------ keys

    void SwapKeys()
    {
        var ends = Ends().ToArray();
        foreach (string bone in was.Keys.Keys.Union(was.Keys.Keys.Select(Opposite)).Where(bone => Index(bone) >= 0 && Index(Opposite(bone)) >= 0))
        {
            string other = Opposite(bone);
            // The frames of its keys and of the other side's.
            int[] swapped = [.. Frames(bone).Union(Frames(other)).Where(frame => frame >= from && frame <= to).Union(ends.Select(end => end.Frame))];
            // What looks the same from both sides needs no keys.
            if (swapped.All(frame => IsSame(Mirrored(other, was.Sample(skeleton, other, frame)), was.Sample(skeleton, bone, frame))))
                continue;
            ped.RemoveKeys(swapped.Concat(Frames(bone).Where(GoesBetween)).Select(frame => new Gta6KeyPlace(bone, frame)));
            foreach (int frame in swapped)
                if ((was.KeyAt(new Gta6KeyPlace(other, frame)) ?? (ends.Any(end => end.Frame == frame) ? was.Sample(skeleton, other, frame) : null)) is { } key)
                    ped.SetKey(new Gta6KeyPlace(bone, frame), Mirrored(other, key));
            foreach (var (_, stays) in ends)
                if (was.KeyAt(new Gta6KeyPlace(bone, stays)) == null)
                    ped.SetKey(new Gta6KeyPlace(bone, stays), was.Sample(skeleton, bone, stays));
        }

        bool GoesBetween(int frame) => ends.Any(end => frame > Math.Min(end.Frame, end.Stays) && frame < Math.Max(end.Frame, end.Stays));
    }

    IEnumerable<int> Frames(string bone) => was.Keys.TryGetValue(bone, out var track) ? track.Keys : [];

    // Where the mirrored frames end with something beside them, and where that is as it was: the ped goes over between the two. From
    // a keyed pose that is the next one the ped has, and otherwise some frames away.
    IEnumerable<(int Frame, int Stays)> Ends()
    {
        int[] poses = [.. was.Keys.Values.SelectMany(track => track.Keys).Distinct().Order()];
        if (from > 0)
            yield return (from, poses.LastOrDefault(frame => frame < from, from) is var last && Leads(from) && from - last >= GoesOver ? last : Math.Max(0, from - GoesOver));
        if (to < project.LastFrame)
            yield return (to, poses.FirstOrDefault(frame => frame > to, to) is var next && Leads(to) && next - to >= GoesOver ? next : Math.Min(project.LastFrame, to + GoesOver));

        bool Leads(int end) => isPose || poses.Contains(end);
    }

    static bool IsSame(Gta6PoseKey one, Gta6PoseKey other) =>
        MathF.Abs(Quaternion.Dot(one.Rotation, other.Rotation)) > 0.999999f && Vector3.Distance(one.Offset, other.Offset) < 1e-4f;

    // The key that shows on the other side.
    Gta6PoseKey Mirrored(string bone, Gta6PoseKey key)
    {
        // Seen from the ped, and not from the bone, whose own axes are not the mirror's.
        Quaternion here = rest[Index(bone)], there = rest[Index(Opposite(bone))];
        var turn = here * key.Rotation * Quaternion.Conjugate(here);
        if (bone != Gta6ScenePed.RootBone)
            return key with { Rotation = Quaternion.Normalize(Quaternion.Conjugate(there) * Mirrored(turn) * there) };
        var at = skeleton.RestTranslation[skeleton.Root];
        var whole = Mirrored(new Gta6Placement(at + key.Offset, turn));
        return key with { Rotation = Quaternion.Normalize(Quaternion.Conjugate(there) * whole.Turn * there), Offset = whole.Position - at };
    }

    // ------------------------------------------------------------------ places

    int Index(string bone) => Array.IndexOf(skeleton.Bones, bone);

    static Quaternion Mirrored(Quaternion turn) => turn with { Y = -turn.Y, Z = -turn.Z };

    // What is there in the mirror for something in the ped's space whose own left and right are alike.
    Gta6Placement Mirrored(Gta6Placement place)
    {
        var (position, turn) = middle.Undo(place);
        return middle.Apply(new Gta6Placement(position with { X = -position.X }, Mirrored(turn)));
    }

    // The same for an object. A weapon has its sides at its Y: its barrel goes along X.
    Gta6Placement Mirrored(Gta6SceneObject thing, Gta6Placement place) =>
        Mirrored(place) is var mirrored && (thing.Kind == Gta6ObjectKind.Weapon || thing.Model?.StartsWith("w_", StringComparison.Ordinal) == true) ? mirrored with { Turn = mirrored.Turn * new Quaternion(0, 0, 1, 0) } : mirrored;

    // And for a bone: where the one on the other side is.
    Gta6Placement Mirrored(string bone, Gta6Placement place)
    {
        var mirrored = Mirrored(place with { Turn = place.Turn * Quaternion.Conjugate(rest[Index(bone)]) });
        return mirrored with { Turn = Quaternion.Normalize(mirrored.Turn * rest[Index(Opposite(bone))]) };
    }

    // Where something is that is on a bone of the ped, from the one on the other side; from the ped's place without a bone.
    Gta6Placement OnOther(string? bone, Gta6Placement on, Func<Gta6Placement, Gta6Placement> mirrored)
    {
        if (bone == null)
            return mirrored(on);
        // However the bone is turned, it comes to the same.
        var turned = new Gta6Placement(Vector3.Zero, rest[Index(bone)]);
        return Mirrored(bone, turned).Undo(mirrored(turned.Apply(on)));
    }

    // ------------------------------------------------------------------ holds

    void SwapHolds()
    {
        foreach (var other in project.Peds)
            if (other == ped)
                Change(other.Holds, _ => true, GoesOver, Swapped);
            else
                Change(other.Holds, hold => hold.On == ped.Name && hold.Spot != null, GoesOver, StaysOnOther);
    }

    // What the ped looks at in the scene stays that, wherever it is; a mere point is on its other side. Who looks at its hand looks at the other one.
    void SwapLooks()
    {
        Change(ped.Looks, look => look.On == null, Gta6Look.Ease, look =>
        {
            var place = before.Place(was, look.From);
            return look with { Point = place.Apply(Mirrored(new Gta6Placement(place.Undo(look.Point), Quaternion.Identity)).Position) };
        });
        foreach (var other in project.Peds)
            Change(other.Looks, look => look.On == ped.Name && look.Spot is { } spot && Opposite(spot) != spot, Gta6Look.Ease, look => look with { Spot = Opposite(look.Spot!) });
    }

    // Changes the part of holds or looks that is in the mirrored frames. Beside them the hand, foot or head leaves what it was at, or comes back to it.
    void Change<T>(List<T> holds, Predicate<T> which, int over, Func<T, T> change) where T : Gta6Hold
    {
        T[] changed = [.. holds.SelectMany(hold => !which(hold) || hold.To < from || hold.From > to ? [hold] : Parts(hold)).OrderBy(hold => hold.From)];
        holds.Clear();
        holds.AddRange(changed);

        IEnumerable<T> Parts(T hold)
        {
            if (hold.From <= from - over)
                yield return hold with { To = from - over };
            yield return change(hold with { From = Math.Max(hold.From, from), To = Math.Min(hold.To, to) });
            if (hold.To - over >= to)
                yield return hold with { From = to + over };
        }
    }

    // What a hand or foot of the ped holds on, for the one on the other side.
    Gta6LimbHold Swapped(Gta6LimbHold hold)
    {
        var place = before.Place(was, hold.From);
        var spot = place.Undo(before.Spot(hold.On, hold.Spot, hold.From));
        var held = Mirrored(hold.Limb, spot.Apply(new Gta6Placement(hold.Point, hold.Turn ?? Quaternion.Identity)));
        // What the ped has in a hand is in the other one now.
        if (before.Project.Object(hold.On ?? "") is { } thing && thing.HoldAt(hold.From)?.On == ped.Name)
        {
            var had = place.Undo(before.Place(thing, hold.From));
            spot = Mirrored(thing, had).Apply(had.Undo(spot));
        }
        return Held(hold, spot, held) with { Limb = Opposite(hold.Limb) };
    }

    // Another ped's hand on this one: it stays where it is, and goes with the other side, which moves now as this one did.
    Gta6LimbHold StaysOnOther(Gta6LimbHold hold)
    {
        var spot = before.Place(was, hold.From).Undo(before.Spot(hold.On, hold.Spot, hold.From));
        return Held(hold, Mirrored(hold.Spot!, spot), spot.Apply(new Gta6Placement(hold.Point, hold.Turn ?? Quaternion.Identity))) with { Spot = Opposite(hold.Spot!) };
    }

    // A hold that has a hand or foot somewhere, both given in the ped's space.
    static Gta6LimbHold Held(Gta6LimbHold hold, Gta6Placement spot, Gta6Placement held)
    {
        var (point, turn) = spot.Undo(held);
        return hold with { Point = point, Turn = hold.Turn == null ? null : turn };
    }

    // ------------------------------------------------------------------ things on the ped

    void SwapCarried()
    {
        foreach (var thing in project.Objects)
        {
            Gta6ObjectHold[] holds = [.. thing.Holds.SelectMany(hold => hold.On != ped.Name || hold.To < from || hold.From > to ? [hold] : Parts(thing, hold))];
            thing.Release(_ => true);
            foreach (var hold in holds)
                thing.Hold(hold);
        }
        foreach (var effect in project.Effects.Where(effect => effect.On == ped.Name && effect.From >= from && effect.From <= to))
        {
            var (at, turn) = OnOther(effect.Spot, effect.Placed, Mirrored);
            (effect.Spot, effect.At, effect.Heading, effect.Turn) = (effect.Spot == null ? null : Opposite(effect.Spot), at, 0, turn);
        }
    }

    // A thing goes over to the other hand before the mirrored frames, and back after them.
    IEnumerable<Gta6ObjectHold> Parts(Gta6SceneObject thing, Gta6ObjectHold hold)
    {
        int start = hold.From >= from ? hold.From : Math.Max(hold.From, from - GoesOver), end = Math.Min(hold.To, to);
        if (hold.From < start)
            yield return hold with { To = start - 1, Falls = false };
        var (point, turn) = OnOther(hold.Spot, new Gta6Placement(hold.Point, hold.Turn), place => Mirrored(thing, place));
        yield return hold with
        {
            From = start, To = end, Spot = hold.Spot == null ? null : Opposite(hold.Spot), Point = point, Turn = turn, Thrown = hold.Thrown && start == hold.From, Falls = hold.Falls && end == hold.To,
        };
        if (hold.To > end)
            yield return hold with { From = end + 1, Thrown = false };
    }
}
