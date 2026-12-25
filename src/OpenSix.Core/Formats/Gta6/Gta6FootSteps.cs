using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A foot coming down, at a time of the clip in seconds.</summary>
public readonly record struct Gta6FootStep(float Time, bool Right);

/// <summary>
/// Finds where a clip's feet come down, for the foot tags the game's clips carry: a tag named <c>Foot</c> with the flags
/// <c>Heel</c> (set in practically all of them) and <c>Right</c>, at the moment of the step.
/// </summary>
public static class Gta6FootSteps
{
    internal static readonly uint TagName = GtaHash.Joaat("Foot"), HeelName = GtaHash.Joaat("Heel"), RightName = GtaHash.Joaat("Right");

    /// <summary>A foot has left the ground above the first height (metres over its lowest) and is down again below the second.</summary>
    const float Lifted = 0.035f, Down = 0.02f;

    /// <summary>A clip whose feet stay this far above where they stand in the rest pose never touches the ground: it flies.</summary>
    const float Airborne = 0.25f;

    public static IReadOnlyList<Gta6FootStep> Detect(Gta6ClipSource clip, Gta6TargetSkeleton skeleton)
    {
        string[][] feet = [["SKEL_L_Foot", "SKEL_L_Toe0"], ["SKEL_R_Foot", "SKEL_R_Toe0"]];
        var heights = feet.Select(bones => Heights(clip, skeleton, bones)).ToArray();
        if (heights.Any(h => h == null))
            return [];
        // One ground for both feet: a clip can hold one of them up throughout.
        var ground = Enumerable.Range(0, heights[0]![0].Length).Select(bone => heights.Min(h => h!.Min(frame => frame[bone]))).ToArray();
        var (_, rest) = Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation);
        var standing = feet[0].Select(bone => Array.IndexOf(skeleton.Bones, bone)).Where(i => i >= 0).Select(i => rest[i].Z);
        if (ground.Zip(standing, (lowest, stand) => lowest - stand).Min() > Airborne)
            return [];
        var steps = new List<Gta6FootStep>();
        for (int side = 0; side < 2; side++)
        {
            bool lifted = false;
            for (int f = 0; f < clip.FrameCount; f++)
            {
                // The heel or the toes, whichever is nearer to the ground.
                float height = heights[side]![f].Select((h, bone) => h - ground[bone]).Min();
                if (height > Lifted)
                    lifted = true;
                else if (lifted && height < Down)
                {
                    lifted = false;
                    steps.Add(new Gta6FootStep(f / clip.FramesPerSecond, side == 1));
                }
            }
        }
        return [.. steps.OrderBy(step => step.Time)];
    }

    // The heights of a leg's bones in every frame, from the clip's own tracks; the mover travels level. Null without the bones.
    static float[][]? Heights(Gta6ClipSource clip, Gta6TargetSkeleton skeleton, string[] bones)
    {
        var indexes = bones.Select(bone => Array.IndexOf(skeleton.Bones, bone)).Where(i => i >= 0).ToArray();
        if (indexes.Length == 0)
            return null;
        var rotations = skeleton.Bones.Select(bone => Track(clip, bone, Gta6ClipMatch.BoneRotation)).ToArray();
        var positions = Track(clip, skeleton.Bones[skeleton.Root], Gta6ClipMatch.BoneTranslation);
        var rotation = (Quaternion[])skeleton.RestRotation.Clone();
        var translation = (Vector3[])skeleton.RestTranslation.Clone();
        var result = new float[clip.FrameCount][];
        for (int f = 0; f < result.Length; f++)
        {
            for (int i = 0; i < rotation.Length; i++)
                if (rotations[i] is { } track)
                    rotation[i] = Quaternion.Normalize(new Quaternion(track[f].X, track[f].Y, track[f].Z, track[f].W));
            if (positions != null)
                translation[skeleton.Root] = new Vector3(positions[f].X, positions[f].Y, positions[f].Z) * skeleton.Size;
            var (_, position) = Gta6AnimationRetarget.Forward(skeleton.Parents, rotation, translation);
            result[f] = [.. indexes.Select(i => position[i].Z)];
        }
        return result;
    }

    static Vector4[]? Track(Gta6ClipSource clip, string bone, uint type)
    {
        uint id = GtaHash.Joaat(bone);
        for (int i = 0; i < clip.Tracks.Count; i++)
            if (clip.Tracks[i].BoneId == id && clip.Tracks[i].Type == type)
                return clip.Values[i];
        return null;
    }
}
