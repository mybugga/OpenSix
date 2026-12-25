using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Has a scene end as it starts, so that it can go over and over.</summary>
static class Gta6Loop
{
    /// <summary>
    /// Has peds and objects end as they start: by their keys, which come back over the last frames, by what the peds' hands and feet are
    /// on, and by what they look at. How far a ped has gone and turned stays.
    /// </summary>
    /// <param name="frames">How many frames before the end the keys come back in.</param>
    /// <param name="back">Whether an object that has gone somewhere comes back too. Otherwise it is left there, as what a ped pushes along is.</param>
    /// <returns>The objects that are somewhere else at the end than at the start.</returns>
    public static Gta6SceneObject[] Close(Gta6AnimationProject project, IReadOnlyList<Gta6ScenePart> parts, int frames, bool back, Gta6SceneAssets assets)
    {
        int last = project.LastFrame;
        foreach (var ped in parts.OfType<Gta6ScenePed>())
            ped.Close(assets.Skeleton(ped.Female), last, frames);
        foreach (var thing in parts.OfType<Gta6SceneObject>())
            thing.Close(last, frames, back);
        // What the peds hold on to is by now where it will be at the end.
        var scene = new Gta6Scene(project, assets);
        foreach (var ped in parts.OfType<Gta6ScenePed>())
            CloseHolds(scene, ped, assets.Skeleton(ped.Female), last);
        return [.. parts.OfType<Gta6SceneObject>().Where(thing => (thing.HoldAt(last) is not { } hold || hold != thing.HoldAt(0)) && !IsAt(scene.Place(thing, 0), scene.Place(thing, last)))];
    }

    static void CloseHolds(Gta6Scene scene, Gta6ScenePed ped, Gta6TargetSkeleton skeleton, int last)
    {
        // Where its keys have the ped: what goes along with it goes as this does.
        Gta6Placement Root(int frame)
        {
            var key = ped.Sample(Gta6ScenePed.RootBone, frame);
            return scene.Place(ped, frame).Apply(new Gta6Placement(skeleton.RestTranslation[skeleton.Root] + key.Offset, skeleton.RestRotation[skeleton.Root] * key.Rotation));
        }
        Gta6Placement Along(Gta6Placement atStart) => Root(last).Apply(Root(0).Undo(atStart));
        Gta6Placement Held(Gta6LimbHold hold, int frame)
        {
            var spot = scene.Spot(hold.On, hold.Spot, frame);
            return new Gta6Placement(spot.Apply(hold.Point), hold.Turn is { } turn ? spot.Turn * turn : Root(frame).Turn);
        }
        Close(ped.Holds, last, Gta6LimbHold.Ease, (one, other) => one.Limb == other.Limb, Held, Along,
            (hold, at) => hold with { On = null, Spot = null, Point = at.Position, Turn = hold.Turn == null ? null : at.Turn });
        Close(ped.Looks, last, Gta6Look.Ease, (_, _) => true, (look, frame) => new Gta6Placement(scene.LookedAt(look, frame), Root(frame).Turn), Along,
            (look, at) => look with { On = null, Spot = null, Point = at.Position });
    }

    /// <summary>
    /// Has what is on at the end be what is on at the start, seen from the ped: one that is where that is goes on into it, any other is over
    /// by then, and what was over comes again.
    /// </summary>
    /// <param name="ease">The frames one takes to come on and to go.</param>
    /// <param name="same">Whether two are of the same hand, foot or head.</param>
    /// <param name="place">Where one has it at a frame.</param>
    /// <param name="along">Where a place of the start is at the end when it goes along with the ped.</param>
    /// <param name="put">One that has it at a place of the scene instead.</param>
    static void Close<T>(List<T> holds, int last, int ease, Func<T, T, bool> same, Func<T, int, Gta6Placement> place, Func<Gta6Placement, Gta6Placement> along,
        Func<T, Gta6Placement, T> put) where T : Gta6Hold
    {
        var first = holds.Where(hold => hold.From < ease).Select(hold => (Hold: hold, At: along(place(hold, 0)))).ToList();
        foreach (var hold in holds.Where(hold => hold.To > last - ease && hold.From < last + ease).ToArray())
        {
            int next = first.FindIndex(start => same(start.Hold, hold) && IsAt(start.At, place(hold, last))), index = holds.IndexOf(hold);
            // As far from the end as the one it goes on into is from the start, it is on as much.
            int to = last - (next < 0 ? ease : first[next].Hold.From);
            if (hold.From > to)
            {
                holds.RemoveAt(index);
                continue;
            }
            holds[index] = hold with { To = to };
            if (next >= 0)
                first.RemoveAt(next);
        }
        foreach (var (hold, at) in first)
        {
            var again = hold with { From = last + hold.From, To = last + hold.From };
            Gta6Hold.Put(holds, IsAt(at, place(hold, last)) ? again : put(again, at), other => same(other, hold));
        }
    }

    static bool IsAt(Gta6Placement one, Gta6Placement other)
    {
        // Half a centimetre, half a degree.
        const float Near = 5e-3f, Turned = 0.99999f;
        return Vector3.Distance(one.Position, other.Position) < Near && MathF.Abs(Quaternion.Dot(one.Turn, other.Turn)) > Turned;
    }
}
