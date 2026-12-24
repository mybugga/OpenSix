using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Makes a ped's clip from its poses, with the tracks the game's own ped clips carry: the root's rotation and position, a
/// rotation for every <c>SKEL_</c> bone (its rest pose where nothing drives it) and the mover's.
/// </summary>
public static class Gta6PedClip
{
    static readonly uint Rotation = Gta6ClipMatch.BoneRotation, Translation = Gta6ClipMatch.BoneTranslation;

    /// <param name="rootRotation">The root's rotation in model space, where the ped faces +Y (<see cref="FaceForward"/>), one per frame.</param>
    /// <param name="rootPosition">The root's position in model space, one per frame.</param>
    /// <param name="local">For each bone of the skeleton its rotations relative to its parent, or null for its rest pose.</param>
    public static Gta6ClipSource Create(string name, float framesPerSecond, Gta6TargetSkeleton skeleton, Quaternion[] rootRotation,
        Vector3[] rootPosition, Quaternion[]?[] local, Gta6ClipTravel travel = Gta6ClipTravel.Mover)
    {
        int frames = rootRotation.Length, root = skeleton.Root;
        var mover = travel == Gta6ClipTravel.Mover ? Gta6MoverTravel.Take(rootRotation, rootPosition, framesPerSecond) : Gta6MoverTravel.StillPath(rootRotation, rootPosition);
        var tracks = new List<Gta6AnimationTrack>();
        var values = new List<Vector4[]>();
        void Add(uint bone, uint type, int format, Vector4[] frameValues)
        {
            tracks.Add(new Gta6AnimationTrack(bone, type, format));
            values.Add(frameValues);
        }
        uint rootId = GtaHash.Joaat(skeleton.Bones[root]);
        Add(rootId, Rotation, Gta6AnimationTrack.QuaternionFormat, Continuous(mover.RootRotation));
        Add(rootId, Translation, Gta6AnimationTrack.Vector3Format, [.. mover.RootPosition.Select(p => new Vector4(p, 0))]);
        for (int i = 0; i < skeleton.Bones.Length; i++)
            if (i != root && skeleton.Bones[i].StartsWith("SKEL_", StringComparison.Ordinal))
                Add(GtaHash.Joaat(skeleton.Bones[i]), Rotation, Gta6AnimationTrack.QuaternionFormat,
                    Continuous(local[i] ?? Enumerable.Repeat(skeleton.RestRotation[i], frames)));
        Add(0, Gta6ClipDictionaryWriter.MoverTranslation, Gta6AnimationTrack.Vector3Format, [.. mover.Position.Select(p => new Vector4(p, 0))]);
        Add(0, Gta6ClipDictionaryWriter.MoverRotation, Gta6AnimationTrack.QuaternionFormat, Continuous(mover.Rotation));
        Add(0, 0xBD8D191D, Gta6AnimationTrack.QuaternionFormat, Continuous(Enumerable.Repeat(Quaternion.Identity, frames)));
        Add(0, 0x60D0644C, Gta6AnimationTrack.FloatFormat, new Vector4[frames]);
        return new Gta6ClipSource(name, framesPerSecond, tracks, values);
    }

    /// <summary>
    /// Turns a root posed from its skeleton's rest pose to where the ped faces. A ped's skeleton rests facing -Y, but the ped
    /// faces +Y: in the game's clips the root stands half a turn from its rest pose. Without it a ped plays the clip facing
    /// backwards and is carried backwards.
    /// </summary>
    public static void FaceForward(Quaternion[] rootRotation, Vector3[] rootPosition)
    {
        var halfTurn = new Quaternion(0, 0, 1, 0);
        for (int f = 0; f < rootRotation.Length; f++)
        {
            rootRotation[f] = Quaternion.Normalize(halfTurn * rootRotation[f]);
            rootPosition[f] = Vector3.Transform(rootPosition[f], halfTurn);
        }
    }

    // The rotations as track values, each on the same side as the one before so that they blend the short way.
    static Vector4[] Continuous(IEnumerable<Quaternion> rotations)
    {
        var result = rotations.Select(q => new Vector4(q.X, q.Y, q.Z, q.W)).ToArray();
        for (int f = 1; f < result.Length; f++)
            if (Vector4.Dot(result[f], result[f - 1]) < 0)
                result[f] = -result[f];
        return result;
    }
}
