using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>How a hand is on one of a weapon's grips.</summary>
/// <param name="Fingers">Each bone of its fingers with how it is turned from the one that carries it.</param>
/// <param name="Place">Where the weapon's bone for the hand is from the hand, and how it is turned.</param>
sealed record Gta6WeaponGrip(IReadOnlyDictionary<string, Quaternion> Fingers, Gta6Placement Place)
{
    const string Police = "gameplay@ai_combat@cop_*@", Round = "gameplay@combat@weapon@grip@";

    // The kinds of grip: the game's clips that have a hand on such a one; * stands for whose hand it is. The police have both hands on their weapons.
    public const string Pistol = Police + "shortarm@base@standing@aim@idle@stance_lw", LongGun = Police + "longarm@base@standing@aim@idle@stance_lw",
        Box = Round + "primary@vertical_box@normal@*@rh", Slim = Round + "primary@pistol@normal@*@rh", Stock = Round + "primary@straight@normal@*@rh", Tube = Round + "primary@rpg@normal@*@rh",
        FrontHandle = Round + "secondary@vertical@cylinder@normal@*@lh", Shaft = Round + "primary@sports@tennis_racket@normal@*@stand@rh", Rod = Round + "primary@sports@poolcue@cover@*@stand@rh",
        Ball = Round + "primary@thrown@sphere@normal@*@rh", Lamp = Round + "primary@tool@flashlight@closed_fist@*@rh", Camera = Round + "primary@tool@camera@normal@*@rh",
        Binoculars = Round + "primary@tool@binoculars_small@normal@*@rh";

    static readonly string[] Men = ["default", "m"], Women = ["female_172", "f"];

    // Where the police have a pistol, from the right hand.
    static readonly Gta6Placement Usual = new(new(0.0855f, 0.025f, -0.0323f), Quaternion.Normalize(new(0.191f, 0.152f, -0.072f, 0.967f)));

    /// <summary>
    /// Reads it from the game's clip of such a grip. Where there is none to read, the fingers have a shape of OpenSix's own (<see cref="Gta6HandPose"/>).
    /// </summary>
    /// <param name="kind">One of the kinds above; null when it is none of them.</param>
    /// <param name="isSecond">Whether the hand is on the weapon while the other one holds it.</param>
    public static Gta6WeaponGrip Read(Gta6SceneAssets assets, string? kind, bool female, string hand, bool isSecond, string shape)
    {
        // The game has weapons in the right hand and the left one on them too. The other way about, each hand is as a mirror shows the other.
        string shown = isSecond ? Gta6HandPose.LeftHand : Gta6HandPose.RightHand;
        var skeleton = assets.Skeleton(female);
        var pose = Gta6Scene.RestPose(skeleton);
        Gta6Placement? place = null;
        if (ClipOf(assets, kind, female) is var (clip, closed))
        {
            closed.PoseOnTheSpot(0, pose);
            // The bone that has the weapon. The police's left hand is brought to the weapon that the right one has.
            place = Gta6ClipMatch.PlaceOf(clip, shown.Replace("SKEL", isSecond && kind!.StartsWith(Police, StringComparison.Ordinal) ? "IK" : "WH"), skeleton.Size);
        }
        else
            Gta6HandPose.Find(shape).Apply(skeleton, shown, 1, pose);
        var usual = Usual with { Position = Usual.Position * skeleton.Size };
        var at = place ?? (isSecond ? Mirrored(usual) : usual);
        return new(Enumerable.Range(0, pose.Length).Where(bone => Gta6HandPose.HandOf(skeleton.Bones[bone]) == hand).ToDictionary(bone => skeleton.Bones[bone], Turn), hand == shown ? at : Mirrored(at));

        Quaternion Turn(int bone)
        {
            if (hand == shown)
                return pose[bone].Rotation;
            int other = Array.IndexOf(skeleton.Bones, Gta6Mirror.Opposite(skeleton.Bones[bone]));
            return Quaternion.Normalize(skeleton.RestRotation[bone] * Mirrored(Quaternion.Conjugate(skeleton.RestRotation[other]) * pose[other].Rotation));
        }
    }

    // The bones of one hand are those of the other in a mirror that has their Z the other way round.
    static Quaternion Mirrored(Quaternion turn) => turn with { X = -turn.X, Y = -turn.Y };

    static Gta6Placement Mirrored(Gta6Placement place) => new(place.Position with { Z = -place.Position.Z }, Mirrored(place.Turn));

    // The game's clip of such a grip; null when it has none. Of some grips there are several, for a hand that is near the body or far from it, as it is to aim.
    static (Gta6Clip Clip, Gta6ClipPoses Closed)? ClipOf(Gta6SceneAssets assets, string? kind, bool female)
    {
        const float AnyRate = 30;
        if (assets.Clips == null || kind == null)
            return null;
        // Not every grip is there for both.
        foreach (string whose in female ? Women.Concat(Men) : Men.Concat(Women))
            try
            {
                if (assets.Clips(kind.Replace("*", whose), female).Clips.OrderBy(clip => !clip.Name.Contains("far", StringComparison.Ordinal)).ThenBy(clip => clip.Name.Length).FirstOrDefault() is { } clip)
                    return (clip, Gta6ClipPoses.Read(clip, assets.Skeleton(female), AnyRate, 0, 0));
            }
            catch (ArgumentException)
            {
                // There is no such dictionary, or it is for another body.
            }
        return null;
    }
}
