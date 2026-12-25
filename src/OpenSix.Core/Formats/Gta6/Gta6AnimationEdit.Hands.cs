namespace OpenSix.Core.Formats.Gta6;

// Poses by their names, and the shapes hands have by keys or while they hold something.
public sealed partial record Gta6AnimationEdit
{
    Gta6EditResult ApplyPose(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        string name = Pose ?? throw new ArgumentException("Say which pose.");
        int frame = FrameOf(project, Frame, "frame");
        if (Gta6HandPose.Named(name) is not { } shape)
        {
            var pose = Gta6ReadyPose.Find(name);
            if (Bone != null)
                throw new ArgumentException($"{pose.Name} is a pose of the whole body. bone is for the shape of one hand: {Gta6HandPose.Names}.");
            pose.Apply(project, ped, frame, assets);
            return new Gta6EditResult($"posed {ped.Name} at frame {frame}", ped.Name, null, frame);
        }
        var skeleton = assets.Skeleton(ped.Female);
        string? hand = Bone == null ? null : FindBone(skeleton, Bone);
        if (hand != null && !Gta6HandPose.IsHand(hand))
            throw new ArgumentException($"{shape.Name} is the shape of a hand: give L_Hand or R_Hand as the bone, or none for both.");
        foreach (string shaped in hand == null ? Gta6HandPose.Hands : [hand])
            CheckFingersFree(project, ped, shaped, frame, assets);
        shape.Apply(ped, skeleton, hand, frame);
        return new Gta6EditResult($"gave {ped.Name}'s {(hand == null ? "hands" : ShortName(hand))} the shape {shape.Name} at frame {frame}", ped.Name, hand, frame);
    }

    // Says so when a hand has its shape from what it holds at a frame: keys for its fingers would do nothing there.
    static void CheckFingersFree(Gta6AnimationProject project, Gta6ScenePed ped, string hand, int frame, Gta6SceneAssets assets)
    {
        if (project.ShapedBy(ped, hand, frame) is { } hold)
            throw new ArgumentException($"{ped.Name}'s {ShortName(hand)} has the shape {hold.HandPose!.Name} while it holds, from frame {hold.From} to {hold.To}: " +
                "hold with another hand, or without one to key the fingers there.");
        CheckOffGrips(project, ped, hand, frame, assets);
    }

    // The shape wanted of the hand that holds.
    Gta6HandPose? HoldingPose(Gta6Hold hold) => Hand == null ? null : Gta6HandPose.IsHand(hold.Holding) ? Gta6HandPose.Find(Hand)
        : throw new ArgumentException("hand is the shape of a ped's hand while it holds, and here no hand does.");
}
