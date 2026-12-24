using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Setting shoes on the wearer's feet.</summary>
public static partial class Gta6PedPartConverter
{
    // The foot and the shoe around it are measured this high above their lowest point; the shoe is moved whole up to the
    // first height above its sole and not at all from the second, so a boot's shaft stays on the leg.
    const float FootHeight = 0.08f, MovedWhole = 0.10f, MovedNone = 0.25f;
    // The room at the toes and heel, and how far under the foot the game's own shoes have their soles.
    const float ShoeRoom = 0.004f, SoleUnderFoot = 0.018f;
    const float MostSlide = 0.05f, MostSink = 0.012f, MostLonger = 1.08f;
    // The back of the shoe is measured in steps of this height, over this width either side of the middle of the heel.
    const float HeelStep = 0.01f, HeelWidth = 0.02f, HeelRoom = 0.008f, MostHeel = 0.025f;

    /// <summary>
    /// Moves each shoe along its foot so the foot is in the middle of it, longer if the foot would not fit, and down where
    /// its sole is thinner than the game's. GTA V's feet stand further back under the leg: a shoe moved with the leg's bones
    /// alone left the toes 2 cm out in front (2026-12-22). Returns how far the shoes slid, the furthest of the two.
    /// </summary>
    internal static float SlideOntoFeet(IList<Vector3> positions, IReadOnlyList<Vector3> skin)
    {
        float furthest = 0;
        foreach (int side in (int[])[-1, 1])
        {
            var foot = Low([.. skin.Where(point => point.X * side > 0)]);
            var worn = Enumerable.Range(0, positions.Count).Where(v => positions[v].X * side > 0).ToList();
            var shoe = Low([.. worn.Select(v => positions[v])]);
            if (foot is not var (footSole, footToe, footHeel) || shoe is not var (sole, toe, heel) || heel - toe < 0.05f)
                continue;
            float longer = Math.Clamp((footHeel - footToe + 2 * ShoeRoom) / (heel - toe), 1, MostLonger), middle = (toe + heel) / 2;
            float slide = Math.Clamp((footToe + footHeel) / 2 - middle, -MostSlide, MostSlide);
            float sink = Math.Clamp(footSole - SoleUnderFoot - sole, -MostSink, 0);
            foreach (int v in worn)
            {
                var position = positions[v];
                float t = Math.Clamp((position.Z - sole - MovedWhole) / (MovedNone - MovedWhole), 0, 1);
                float share = 1 - t * t * (3 - 2 * t);
                positions[v] = position + new Vector3(0, slide + (position.Y - middle) * (longer - 1), sink) * share;
            }
            RoomForHeel(positions, worn, [.. skin.Where(point => point.X * side > 0)]);
            if (Math.Abs(slide) > Math.Abs(furthest))
                furthest = slide;
        }
        return furthest;

        // The lowest height of a foot or shoe, and its ends along the foot (the toes point to -y).
        static (float Sole, float Toe, float Heel)? Low(List<Vector3> points)
        {
            if (points.Count == 0)
                return null;
            float sole = points.Min(point => point.Z);
            var low = points.Where(point => point.Z < sole + FootHeight).ToList();
            return (sole, low.Min(point => point.Y), low.Max(point => point.Y));
        }
    }

    // Moves the back of a shoe out behind the heel where the heel comes through it, all of its layers alike at a height,
    // the more the nearer the back. Nothing above the shoe's rim at the back counts.
    static void RoomForHeel(IList<Vector3> positions, List<int> worn, List<Vector3> skin)
    {
        float sole = worn.Min(v => positions[v].Z), back = worn.Max(v => positions[v].Y);
        var low = worn.Where(v => positions[v].Z < sole + FootHeight).Select(v => positions[v]).ToList();
        float toe = low.Min(point => point.Y), ankle = back - (back - toe) * 0.35f;
        var heel = skin.Where(point => point.Z < sole + 2 * FootHeight && point.Y > ankle).ToList();
        if (heel.Count == 0)
            return;
        float middle = heel.MaxBy(point => point.Y).X;
        var behind = worn.Select(v => positions[v]).Where(point => point.Y > ankle && Math.Abs(point.X - middle) < HeelWidth).ToList();
        if (behind.Count == 0)
            return;
        int steps = (int)((behind.Max(point => point.Z) - sole) / HeelStep) + 1;
        float Back(IEnumerable<Vector3> points, int step) => points.Where(point => Math.Abs(point.X - middle) < HeelWidth &&
            Math.Abs(point.Z - (sole + (step + 0.5f) * HeelStep)) < HeelStep / 2).Select(point => point.Y).DefaultIfEmpty(float.NaN).Max();
        var room = Enumerable.Range(0, steps).Select(step => Back(heel, step) + HeelRoom - Back(behind, step))
            .Select(gap => float.IsNaN(gap) ? 0 : Math.Clamp(gap, 0, MostHeel)).ToArray();
        if (room.Max() <= 0)
            return;
        // No step is given less than it needs, and its neighbours nearly as much, so the back stays smooth.
        var eased = room.Select((_, step) => room.Select((gap, other) => gap - Math.Abs(other - step) * 0.0025f).Max()).ToArray();
        foreach (int v in worn)
        {
            var position = positions[v];
            float height = Math.Clamp((position.Z - sole) / HeelStep - 0.5f, 0, steps - 1), t = Math.Clamp((position.Y - ankle) / (back - ankle), 0, 1);
            int step = Math.Min((int)height, Math.Max(0, steps - 2));
            float needed = steps == 1 ? eased[0] : eased[step] + (eased[step + 1] - eased[step]) * (height - step);
            positions[v] = position with { Y = position.Y + Math.Max(0, needed) * t * t * (3 - 2 * t) };
        }
    }
}
