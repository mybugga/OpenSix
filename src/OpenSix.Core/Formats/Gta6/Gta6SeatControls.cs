using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What the hands of who drives, rides or flies hold: a grip made for each, a stick and a throttle, or the rim of a wheel.</summary>
internal static class Gta6SeatControls
{
    const string Wheel = "steeringwheel", Throttle = "ik_throttle_plane";
    // Of many bikes only the right grip's bone is known: it turns as the throttle. The left one is opposite.
    const string TwistGrip = "throttle_mover";
    const float Rim = 0.18f, LeastBar = 0.2f;

    // For the left hand (1) or the right one (-1).
    static string[] Grips(string seat, int side)
    {
        string of = seat.Contains("_pside_", StringComparison.Ordinal) ? "pside" : "dside", hand = side > 0 ? "l" : "r";
        return [$"ik_yoke_{of}_hand_{hand}", $"hbgrip_{of}_{hand}", $"hbgrip_{hand}", side > 0 ? Throttle : $"ik_yoke_{of}_hand"];
    }

    public static bool IsDriver(string seat) => seat is "seat_dside_f" or "seat_f";

    /// <summary>The seat of who drives; null when a vehicle has none.</summary>
    public static string? Driver(Gta6SceneModel model) => model.Seats.FirstOrDefault(IsDriver);

    /// <summary>Whether a seat has any: the driver's, and the other pilot's of an aircraft.</summary>
    public static bool IsFor(Gta6SceneModel model, string seat) =>
        seat == Driver(model) || seat == "seat_pside_f" && Grips(seat, -1).Except(Grips("seat_dside_f", -1)).Any(model.Spots.ContainsKey);

    /// <summary>Whether it is an aircraft, by what it is flown with.</summary>
    public static bool Flies(Gta6SceneModel model) => model.Spots.Keys.Any(spot => spot.StartsWith("yoke_", StringComparison.Ordinal) || spot.StartsWith("hbgrip_dside", StringComparison.Ordinal));

    /// <summary>The place for a hand that is nearest to where its palm is, in the vehicle's space; null when nothing tells it.</summary>
    public static Vector3? Near(Gta6SceneModel model, string seat, int side, Vector3 palm)
    {
        foreach (string grip in Grips(seat, side))
            if (model.Spots.TryGetValue(grip, out var place))
                return place.Position;
        if (model.Spots.TryGetValue(Wheel, out var wheel))
        {
            // Its axis is the wheel's own Y.
            var from = wheel.Undo(palm) with { Y = 0 };
            return from.Length() < 1e-3f ? wheel.Position : wheel.Apply(Vector3.Normalize(from) * Rim);
        }
        return model.Spots.TryGetValue(TwistGrip, out var right) && MathF.Abs(right.Position.X) > LeastBar ? right.Position with { X = side * MathF.Abs(right.Position.X) } : null;
    }
}
