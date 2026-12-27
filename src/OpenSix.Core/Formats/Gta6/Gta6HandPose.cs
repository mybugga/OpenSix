using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A shape of a hand, such as a fist, for either hand of any ped. A finger's angles count from where it is straight, so that hands
/// which rest otherwise take the same shape. How the joints turn is in docs/formats/gta6-animation-import.md.
/// </summary>
public sealed class Gta6HandPose
{
    public const string LeftHand = "SKEL_L_Hand", RightHand = "SKEL_R_Hand";

    public static readonly IReadOnlyList<string> Hands = [LeftHand, RightHand];

    // Degrees the thumb is turned from how it rests, to the palm's side, across the palm and about itself, and its two outer joints are bent.
    readonly record struct Thumb(float Down, float Across, float Roll, float Middle, float End);

    // Degrees each joint of a finger is bent from straight, and the finger is spread towards the thumb.
    readonly record struct Finger(float Knuckle, float Middle, float End, float Spread = 0);

    static readonly Thumb OverTheFingers = new(20, 31, -19, 23, 44);
    static readonly Finger IndexIn = new(78, 98, 58), MiddleIn = new(82, 98, 60), RingIn = new(84, 96, 60), LittleIn = new(84, 92, 60);

    public static readonly IReadOnlyList<Gta6HandPose> All =
    [
        // As Jason's hang while he stands about in the game, on an average of his two.
        new("relaxed", "Relaxed", new(5, 11, -14, 5, 14), new(27, 23, 14, -7), new(35, 27, 35, 2), new(28, 36, 20, 6), new(31, 36, 22, 9)),
        new("flat", "Flat", new(0, -12, 0, 0, -5), new(0, 2, 2), new(0, 2, 2), new(0, 2, 2), new(0, 2, 2)),
        new("spread", "Spread", new(-10, -28, 0, -5, -10), new(-8, 4, 4, 10), new(-6, 4, 4, 2), new(-6, 4, 4, -6), new(-8, 4, 4, -14)),
        new("fist", "Fist", OverTheFingers, IndexIn, MiddleIn, RingIn, LittleIn),
        new("grip", "Grip", new(52, 14, -30, 30, 65), new(52, 62, 38), new(56, 62, 38), new(58, 60, 38), new(60, 56, 36)),
        new("clasp", "Round another hand", new(24, 2, -8, 14, 28), new(8, 40, 26, -3), new(14, 72, 42), new(20, 76, 44, 2), new(32, 70, 42, 5)),
        new("trigger", "Trigger finger", new(24, 6, -10, 10, 20), new(26, 44, 18, 6), new(62, 78, 46), new(64, 78, 46), new(66, 74, 44)),
        new("pinch", "Pinch", new(25, 18, -22, 22, 6), new(55, 57, 21), new(34, 38, 20), new(26, 32, 18), new(20, 28, 16)),
        new("point", "Pointing", OverTheFingers, new(0, 6, 4), MiddleIn, RingIn, LittleIn),
        new("thumbs-up", "Thumbs up", new(-18, -38, 0, -8, -18), IndexIn, MiddleIn, RingIn, LittleIn),
        new("peace", "Peace sign", new(26, 40, -11, 25, 51), new(0, 2, 2, 9), new(0, 2, 2, -9), RingIn, LittleIn),
        new("web", "Web shooter", new(-8, -30, 0, -5, -8), new(0, 4, 4, 6), new(78, 92, 50), new(80, 92, 50), new(0, 4, 4, -10)),
    ];

    /// <summary>The shapes' names, to say which there are.</summary>
    public static string Names => string.Join(", ", All.Select(pose => pose.Name));

    readonly Thumb thumb;
    // From the index finger on.
    readonly Finger[] fingers;

    Gta6HandPose(string name, string title, Thumb thumb, params Finger[] fingers)
    {
        (Name, Title) = (name, title);
        (this.thumb, this.fingers) = (thumb, fingers);
    }

    public string Name { get; }
    public string Title { get; }

    /// <summary>The shape of a name; null when there is none.</summary>
    public static Gta6HandPose? Named(string name) => All.FirstOrDefault(pose => pose.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static Gta6HandPose Find(string name) => Named(name) ?? throw new ArgumentException($"A hand has no shape \"{name}\". There are {Names}.");

    public static bool IsHand(string? bone) => bone is LeftHand or RightHand;

    /// <summary>The hand whose finger a bone is of; null for every other bone.</summary>
    public static string? HandOf(string bone) => Hands.FirstOrDefault(hand => bone.StartsWith(FingersOf(hand), StringComparison.Ordinal));

    /// <summary>The bone to look at to see a hand or a finger closely, and how far around it to see, in metres; null for every other bone.</summary>
    public static (string Bone, float Around)? CloseUp(string bone)
    {
        const float Hand = 0.13f, Finger = 0.07f;
        // The middle finger's knuckle is in the middle of a hand.
        return IsHand(bone) ? ($"{FingersOf(bone)}21", Hand) : HandOf(bone) != null ? (bone, Finger) : null;
    }

    static string FingersOf(string hand) => hand.Replace("Hand", "Finger");

    /// <summary>Keys the fingers of a hand at a frame, or of both hands when none is given.</summary>
    public void Apply(Gta6ScenePed ped, Gta6TargetSkeleton skeleton, string? hand, int frame)
    {
        foreach (string shaped in hand == null ? Hands : [hand])
            foreach (var (bone, turn, isInPalm) in Turns(skeleton, shaped))
                // What rests anyway needs no key.
                if (!isInPalm || ped.Keys.ContainsKey(skeleton.Bones[bone]))
                    ped.SetKey(new Gta6KeyPlace(skeleton.Bones[bone], frame), new Gta6PoseKey(turn));
    }

    /// <summary>How the joints of both hands' fingers are turned from rest in this shape, by their bones.</summary>
    public IReadOnlyDictionary<string, Quaternion> Turns(Gta6TargetSkeleton skeleton) =>
        Hands.SelectMany(hand => Turns(skeleton, hand)).Where(joint => !joint.IsInPalm).ToDictionary(joint => skeleton.Bones[joint.Bone], joint => joint.Turn);

    /// <summary>Gives a hand its shape in a pose of local transforms.</summary>
    /// <param name="weight">How far its fingers go there from where the pose has them, 0 to 1.</param>
    public void Apply(Gta6TargetSkeleton skeleton, string hand, float weight, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        foreach (var (bone, turn, _) in Turns(skeleton, hand))
            pose[bone].Rotation = Quaternion.Slerp(pose[bone].Rotation, Quaternion.Normalize(skeleton.RestRotation[bone] * turn), weight);
    }

    // How each joint of a hand's fingers is turned from its rest pose. The first bone of each finger but the thumb is in the palm, and rests.
    IEnumerable<(int Bone, Quaternion Turn, bool IsInPalm)> Turns(Gta6TargetSkeleton skeleton, string hand)
    {
        const int Fingers = 4, Joints = 4;
        for (int finger = 0; finger <= Fingers; finger++)
            for (int joint = 0; joint < Joints; joint++)
                if (Array.IndexOf(skeleton.Bones, $"{FingersOf(hand)}{finger}{joint}") is >= 0 and var bone)
                {
                    // The hands are mirrored: what turns about X or Y in one goes the other way in the other, and what bends doesn't.
                    int side = hand == RightHand ? 1 : -1;
                    yield return finger == 0 ? (bone, Turn(joint, side), false) : (bone, Turn(finger, joint, side, skeleton.RestRotation[bone]), joint == 0);
                }
    }

    Quaternion Turn(int joint, int side) => joint switch
    {
        0 => About(Vector3.UnitY, side * thumb.Down) * Bent(thumb.Across) * About(Vector3.UnitX, side * thumb.Roll),
        1 => Bent(thumb.Middle),
        _ => Bent(thumb.End),
    };

    Quaternion Turn(int finger, int joint, int side, Quaternion rest)
    {
        if (joint == 0)
            return Quaternion.Identity;
        var shape = fingers[finger - 1];
        // A joint is straight when its bone goes on along X of the one before.
        var along = Vector3.Transform(Vector3.UnitX, rest);
        float bentAtRest = MathF.Atan2(-along.Y, along.X) * 180 / MathF.PI;
        return joint switch
        {
            1 => About(Vector3.UnitY, side * shape.Spread) * Bent(shape.Knuckle - bentAtRest),
            2 => Bent(shape.Middle - bentAtRest),
            _ => Bent(shape.End - bentAtRest),
        };
    }

    // Towards the palm.
    static Quaternion Bent(float degrees) => About(-Vector3.UnitZ, degrees);

    static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
}
