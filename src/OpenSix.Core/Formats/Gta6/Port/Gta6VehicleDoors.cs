using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A donor's door: its hinge (the vehicle's space) and the way it turns about z as it opens (1, -1, or 0 when unknown).</summary>
public readonly record struct Gta6DonorDoor(Vector3 At, int Turn);

/// <summary>
/// Which donor door each of a ground vehicle's far doors takes. The C2 school bus's rear door, door_pside_r, is 5.9 m from
/// bus2's of that name, which turns the other way and would open into the bus; bus2's door_dside_r, on the same side, turns
/// its way. Its stop sign is its door_dside_r, a door without a hinge (2026-12-22).
/// </summary>
public static class Gta6VehicleDoors
{
    /// <summary>What a door that can't open is renamed with, so it is drawn on the body as any part without a donor bone.</summary>
    public const string Fixed = "fixed_";

    /// <summary>
    /// New names for the model's doors whose hinge the donor's of their name can't be moved to (see
    /// <see cref="Gta6VehicleBody.HingeMoves"/>): a free donor door's on their side that turns their way, or
    /// <see cref="Fixed"/> and their own for one without a hinge. A door none fits keeps its name.
    /// </summary>
    /// <param name="model">The model's doors' hinges, as they lie on the donor.</param>
    /// <param name="axes">The axis each of the model's panels opens about; empty for an older export, which renames none.</param>
    public static Dictionary<string, string> Pair(IReadOnlyDictionary<string, Vector3> model, IReadOnlyDictionary<string, Vector3> axes,
        IReadOnlyDictionary<string, Gta6DonorDoor> donor)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (axes.Count == 0)
            return names;
        var far = model.Where(d => Gta6DoorAxes.IsDoor(d.Key) && donor.TryGetValue(d.Key, out var own)
            && !Gta6VehicleBody.HingeMoves(d.Key.ToLowerInvariant(), own.At, d.Value - own.At, null)).ToList();
        foreach (var (door, _) in far.Where(d => !axes.ContainsKey(d.Key)))
            names[door] = Fixed + door.ToLowerInvariant();
        var free = donor.Keys.Where(d => !model.ContainsKey(d) || far.Any(f => f.Key.Equals(d, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var (door, at) in far.Where(d => axes.TryGetValue(d.Key, out var axis) && Gta6DoorAxes.Kind(axis) == Gta6DoorKind.Swing))
        {
            var fits = free.Where(d => donor[d].At.X * at.X > 0 && donor[d].Turn == MathF.Sign(axes[door].Z))
                .OrderBy(d => d.Equals(door, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(d => Vector3.Distance(donor[d].At, at)).ToList();
            if (fits.Count == 0)
                continue;
            free.Remove(fits[0]);
            if (!fits[0].Equals(door, StringComparison.OrdinalIgnoreCase))
                names[door] = fits[0].ToLowerInvariant();
        }
        return names;
    }

    /// <summary><paramref name="values"/> with the renamed doors' keys.</summary>
    public static IReadOnlyDictionary<string, T> Rename<T>(IReadOnlyDictionary<string, T> values, IReadOnlyDictionary<string, string> names)
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
            result[names.GetValueOrDefault(key, key)] = value;
        return result;
    }

    /// <summary>
    /// The way each door turns about z as it opens: by its rotation limit (<paramref name="limits"/>, signed; 0 for a door
    /// that turns about another axis), else, for one of two leaves that meet on one side (bus2's rear doors, without limits),
    /// by where its leaf lies from its hinge: towards the other.
    /// </summary>
    internal static Dictionary<string, Gta6DonorDoor> Turns(IReadOnlyDictionary<string, Vector3> hinges, IReadOnlyDictionary<string, int> limits)
    {
        var doors = new Dictionary<string, Gta6DonorDoor>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, at) in hinges)
        {
            if (!limits.TryGetValue(name, out int turn))
                foreach (var (other, otherAt) in hinges)
                    if (!other.Equals(name, StringComparison.OrdinalIgnoreCase) && char.ToLowerInvariant(other[^1]) == char.ToLowerInvariant(name[^1])
                        && otherAt.X * at.X > 0 && MathF.Abs(otherAt.Y - at.Y) is > 0.2f and < 2)
                        turn = -MathF.Sign(at.X) * MathF.Sign(otherAt.Y - at.Y);
            doors[name] = new Gta6DonorDoor(at, turn);
        }
        return doors;
    }
}
