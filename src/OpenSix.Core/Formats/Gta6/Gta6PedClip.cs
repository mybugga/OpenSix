using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Makes a ped's clip from its poses, with the tracks the game's own ped clips carry: the root's rotation and position, a
/// rotation for every <c>SKEL_</c> bone (where nothing drives it, its rest pose, or a finger's as it hangs by itself) and the mover's.
/// </summary>
public static class Gta6PedClip
{
    static readonly uint Rotation = Gta6ClipMatch.BoneRotation, Translation = Gta6ClipMatch.BoneTranslation;

    /// <param name="rootRotation">The root's rotation in model space, where the ped faces +Y (<see cref="FaceForward"/>), one per frame.</param>
    /// <param name="rootPosition">The root's position in model space, one per frame.</param>
    /// <param name="local">For each bone of the skeleton its rotations relative to its parent, or null where nothing drives it.</param>
    /// <param name="stands">
    /// Where the ped stands from the point that all clips of a scene are given from, on the ground. The mover starts there, as in the
    /// game's clips of peds that do something together.
    /// </param>
    public static Gta6ClipSource Create(string name, float framesPerSecond, Gta6TargetSkeleton skeleton, Quaternion[] rootRotation,
        Vector3[] rootPosition, Quaternion[]?[] local, Gta6ClipTravel travel = Gta6ClipTravel.Mover, Gta6Placement? stands = null)
    {
        var from = stands ?? Gta6Placement.None;
        int frames = rootRotation.Length, root = skeleton.Root;
        var mover = travel is Gta6ClipTravel.Mover or Gta6ClipTravel.Climb
            ? Gta6MoverTravel.Take(rootRotation, rootPosition, framesPerSecond, travel == Gta6ClipTravel.Climb ? Heights(skeleton, rootRotation, rootPosition, local) : null)
            : Gta6MoverTravel.StillPath(rootRotation, rootPosition, seated: travel == Gta6ClipTravel.Seat);
        var tracks = new List<Gta6AnimationTrack>();
        var values = new List<Vector4[]>();
        void Add(uint bone, uint type, int format, Vector4[] frameValues)
        {
            tracks.Add(new Gta6AnimationTrack(bone, type, format));
            values.Add(frameValues);
        }
        uint rootId = GtaHash.Joaat(skeleton.Bones[root]);
        Add(rootId, Rotation, Gta6AnimationTrack.QuaternionFormat, Continuous(mover.RootRotation));
        // The game puts it as much farther out as the ped is bigger than the standard body.
        Add(rootId, Translation, Gta6AnimationTrack.Vector3Format, [.. mover.RootPosition.Select(p => new Vector4(p / skeleton.Size, 0))]);
        for (int i = 0; i < skeleton.Bones.Length; i++)
            if (i != root && skeleton.Bones[i].StartsWith("SKEL_", StringComparison.Ordinal))
                Add(GtaHash.Joaat(skeleton.Bones[i]), Rotation, Gta6AnimationTrack.QuaternionFormat,
                    Continuous(local[i] ?? Enumerable.Repeat(skeleton.Still(i), frames)));
        Add(0, Gta6ClipDictionaryWriter.MoverTranslation, Gta6AnimationTrack.Vector3Format, [.. mover.Position.Select(p => new Vector4(from.Apply(p), 0))]);
        Add(0, Gta6ClipDictionaryWriter.MoverRotation, Gta6AnimationTrack.QuaternionFormat, Continuous(mover.Rotation.Select(turn => from.Turn * turn)));
        Add(0, 0xBD8D191D, Gta6AnimationTrack.QuaternionFormat, Continuous(Enumerable.Repeat(Quaternion.Identity, frames)));
        Add(0, 0x60D0644C, Gta6AnimationTrack.FloatFormat, new Vector4[frames]);
        return new Gta6ClipSource(name, framesPerSecond, tracks, values);
    }

    // How high the feet are in each frame, or what else the body has on the ground. The game keeps a ped a metre over that: as high as the
    // body, one that kneels would be pushed out of the ground, and be shown in the air.
    static float[] Heights(Gta6TargetSkeleton skeleton, Quaternion[] rootRotation, Vector3[] rootPosition, Quaternion[]?[] local)
    {
        var turns = Enumerable.Range(0, skeleton.Bones.Length).Select(skeleton.Still).ToArray();
        var places = skeleton.RestTranslation.ToArray();
        var heights = new float[rootRotation.Length];
        for (int f = 0; f < heights.Length; f++)
        {
            for (int i = 0; i < turns.Length; i++)
                turns[i] = local[i]?[f] ?? turns[i];
            (turns[skeleton.Root], places[skeleton.Root]) = (rootRotation[f], rootPosition[f]);
            heights[f] = skeleton.Lowest(Gta6AnimationRetarget.Forward(skeleton.Parents, turns, places).Position);
        }
        return heights;
    }

    /// <summary>
    /// Turns a root posed from its skeleton's rest pose to where the ped faces. A ped's skeleton rests facing -Y, but the ped
    /// faces +Y: in the game's clips the root stands half a turn from its rest pose. Without it a ped plays the clip facing
    /// backwards and is carried backwards.
    /// </summary>
    public static void FaceForward(Quaternion[] rootRotation, Vector3[] rootPosition)
    {
        for (int f = 0; f < rootRotation.Length; f++)
        {
            rootRotation[f] = Quaternion.Normalize(HalfTurn * rootRotation[f]);
            rootPosition[f] = Vector3.Transform(rootPosition[f], HalfTurn);
        }
    }

    /// <summary>A clip's root as it is posed from the skeleton's rest pose: what <see cref="FaceForward"/> did, undone.</summary>
    internal static (Vector3 Position, Quaternion Rotation) FaceBack(Vector3 rootPosition, Quaternion rootRotation) =>
        (Vector3.Transform(rootPosition, HalfTurn), Quaternion.Normalize(Quaternion.Conjugate(HalfTurn) * rootRotation));

    static readonly Quaternion HalfTurn = new(0, 0, 1, 0);

    // The rotations as track values, each on the same side as the one before so that they blend the short way.
    internal static Vector4[] Continuous(IEnumerable<Quaternion> rotations)
    {
        var result = rotations.Select(q => new Vector4(q.X, q.Y, q.Z, q.W)).ToArray();
        for (int f = 1; f < result.Length; f++)
            if (Vector4.Dot(result[f], result[f - 1]) < 0)
                result[f] = -result[f];
        return result;
    }
}
