using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What of a ped plays an animation. All but the whole body leave the rest to what the ped does meanwhile: walk, drive, stand.</summary>
public enum Gta6PlayPart { Body, Upper, Arms, RightArm, LeftArm, Head }

/// <summary>
/// The four flag fields of the game's call that plays a clip (native 0xB818030E885E113A), to add bits to what the settings give.
/// docs/formats/gta6-animation-playing.md has what is known of the bits.
/// </summary>
/// <param name="Play">Parameter 0x30.</param>
/// <param name="Task">Parameter 0x38.</param>
/// <param name="Limbs">Parameter 0x40.</param>
/// <param name="Physics">Parameter 0x2C.</param>
public sealed record Gta6PlayFlags(ulong Play, ulong Task, ulong Limbs, uint Physics);

/// <summary>How the game plays an animation when the console or a script starts it: they are no part of the clip.</summary>
public sealed record Gta6PlaySettings
{
    const float LeastSpeed = 0.05f, MostSpeed = 10, LongestBlend = 10;

    // Of the game's flags, those whose use is known.
    const ulong Loop = 1, KeepPose = 2, BesideMovement = 1, StopOnMovement = 2, LegsWalkOn = 1 << 15;

    public static readonly Gta6PlaySettings Default = new();

    public Gta6PlayPart Part { get; init; }

    /// <summary>Whether it starts again when it ends.</summary>
    public bool Loops { get; init; }

    /// <summary>Whether the ped stays in the last pose when it ends.</summary>
    public bool KeepsPose { get; init; }

    /// <summary>Whether it ends when the ped is made to move.</summary>
    public bool StopsWhenMoving { get; init; }

    /// <summary>1 is as fast as it was made.</summary>
    public float Speed { get; init; } = 1;

    /// <summary>Seconds in which the ped goes over into it, and out of it.</summary>
    public float BlendIn { get; init; } = 0.125f;
    public float BlendOut { get; init; } = 0.125f;

    /// <summary>Bits to set besides, for who tries out what the game does with them.</summary>
    public Gta6PlayFlags? Extra { get; init; }

    /// <summary>All bits that are given to the game.</summary>
    [JsonIgnore]
    public Gta6PlayFlags Flags => new(
        (Loops ? Loop : 0) | (KeepsPose ? KeepPose : 0) | (Extra?.Play ?? 0),
        (Part != Gta6PlayPart.Body ? BesideMovement : 0) | (StopsWhenMoving ? StopOnMovement : 0) | (Extra?.Task ?? 0),
        (Part != Gta6PlayPart.Body ? LegsWalkOn : 0) | (Extra?.Limbs ?? 0),
        Extra?.Physics ?? 0);

    /// <summary>The name of the body mask in the game's <c>parameterbuffer_filter_configs.psin</c> that lets only the part play; null for the whole body.</summary>
    [JsonIgnore]
    public string? Mask => Part switch
    {
        Gta6PlayPart.Upper => "BONEMASK_UPPERONLY", Gta6PlayPart.Arms => "BothArms_filter", Gta6PlayPart.RightArm => "BONEMASK_ARMONLY_R", Gta6PlayPart.LeftArm => "BONEMASK_ARMONLY_L",
        Gta6PlayPart.Head => "BONEMASK_HEADONLY", _ => null,
    };

    /// <summary>The bones that play with all they carry; null for the whole body.</summary>
    [JsonIgnore]
    public IReadOnlyList<string>? Bones => Part switch
    {
        Gta6PlayPart.Upper => ["SKEL_Spine0"], Gta6PlayPart.Arms => ["SKEL_L_Clavicle", "SKEL_R_Clavicle"], Gta6PlayPart.RightArm => ["SKEL_R_Clavicle"], Gta6PlayPart.LeftArm => ["SKEL_L_Clavicle"],
        Gta6PlayPart.Head => ["SKEL_Head"], _ => null,
    };

    /// <summary>The settings, when the game can take them.</summary>
    public Gta6PlaySettings Checked() => Speed is not (>= LeastSpeed and <= MostSpeed) ? throw new ArgumentException($"The speed is {LeastSpeed} to {MostSpeed} times that of the animation.")
        : BlendIn is not (>= 0 and <= LongestBlend) || BlendOut is not (>= 0 and <= LongestBlend) ? throw new ArgumentException($"A blend takes 0 to {LongestBlend} seconds.") : this;

    /// <summary>What they come to, in words.</summary>
    public string Describe()
    {
        string part = Part switch
        {
            Gta6PlayPart.Upper => "the upper body", Gta6PlayPart.Arms => "both arms", Gta6PlayPart.RightArm => "the right arm", Gta6PlayPart.LeftArm => "the left arm", Gta6PlayPart.Head => "the head", _ => "the whole body",
        };
        return $"{(Loops ? "Over and over" : KeepsPose ? "Once, then keeps the last pose" : "Once")}, with {part}" + (Part == Gta6PlayPart.Body ? "" : " while you walk or drive") +
            (StopsWhenMoving ? ", until you move" : "");
    }
}
