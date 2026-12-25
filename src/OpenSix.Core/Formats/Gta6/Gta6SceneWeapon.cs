using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>How a shot pushes the hand that has the weapon.</summary>
/// <param name="Back">Metres against the way of the shot.</param>
/// <param name="Up">Metres upwards.</param>
/// <param name="Degrees">How far the muzzle turns up.</param>
public readonly record struct Gta6Recoil(float Back, float Up, float Degrees);

/// <summary>What a scene needs of a weapon beside how it looks (<see cref="Gta6SceneModel"/>).</summary>
/// <param name="Spec">The hash the game gives it by.</param>
/// <param name="ShotInterval">The seconds from one shot to the next; null when the game's data doesn't tell.</param>
/// <param name="Damage">The damage of a shot; null when the game's data doesn't tell.</param>
/// <param name="Muzzle">Where its shots come out, in the object's space; null for one that doesn't shoot.</param>
/// <param name="Flash">The effect at the muzzle, in <see cref="Flashes"/>; null for one that doesn't shoot.</param>
/// <param name="FirstGrip">The kind of grip (<see cref="Gta6WeaponGrip"/>) that the hand has which holds it; null for what a hand can't close round, such as a ball.</param>
/// <param name="SecondGrip">The other hand's; null for one that is held with one hand.</param>
public sealed record Gta6SceneWeapon(uint Spec, bool TwoHanded, bool Automatic, float? ShotInterval, float? Damage, Vector3? Muzzle, string? Flash, Gta6Recoil Recoil,
    string? FirstGrip, string? SecondGrip)
{
    /// <summary>The game's particle dictionary with the muzzle flashes.</summary>
    public const string Flashes = "weap_core";

    /// <summary>The bones of a weapon where the hand that holds it goes, and where the other one does.</summary>
    internal const string FirstSpot = "wpn_loc_gripprimary", SecondSpot = "wpn_loc_gripsecondary";

    readonly Dictionary<(bool Female, string Hand, bool IsSecond), Gta6WeaponGrip> grips = [];

    public bool Shoots => Muzzle != null && Flash != null;

    /// <summary>How many frames are between two shots when it shoots as fast as it can.</summary>
    public int FramesBetweenShots(float framesPerSecond)
    {
        const float WithoutOwn = 0.25f;
        return Math.Max(1, (int)MathF.Round((ShotInterval ?? WithoutOwn) * framesPerSecond));
    }

    /// <summary>Reads what is needed of the game for the weapon beside its model, once: its hands on the grips, and the flash.</summary>
    internal void Read(Gta6SceneAssets assets)
    {
        foreach (bool female in new[] { false, true })
            foreach (string hand in Gta6HandPose.Hands)
                foreach (bool isSecond in new[] { false, true })
                    Grip(assets, female, hand, isSecond);
        if (Shoots && assets.Effects != null)
            assets.EffectsOf(Flashes);
    }

    /// <summary>How the game has a hand on the weapon, by its clip for the kind of grip.</summary>
    /// <param name="isSecond">Whether it is the hand that is on the weapon while the other one holds it.</param>
    internal Gta6WeaponGrip Grip(Gta6SceneAssets assets, bool female, string hand, bool isSecond)
    {
        string? kind = isSecond ? SecondGrip : FirstGrip;
        lock (grips)
            return grips.TryGetValue((female, hand, isSecond), out var known) ? known
                : grips[(female, hand, isSecond)] = Gta6WeaponGrip.Read(assets, kind, female, hand, isSecond, kind == null ? "flat" : Shoots && !isSecond ? "trigger" : "grip");
    }
}
