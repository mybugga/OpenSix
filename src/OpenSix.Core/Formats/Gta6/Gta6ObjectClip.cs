using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Makes an object's clip, as the game has them for its hatches and treadmills: the turn and place of each bone, and a mover with
/// the object's own way, given from the same point as the peds' (<see cref="Gta6PedClip"/>).
/// </summary>
static class Gta6ObjectClip
{
    // A track that the game's clips of objects all have, always 1.
    const uint Whole = 0x37FA9CFD, Share = 0x2DEEFADD;

    /// <param name="way">Where the object is in every frame, over the ground at 0.</param>
    public static Gta6ClipSource Create(Gta6AnimationProject project, Gta6SceneObject thing, Gta6ModelParts parts, IReadOnlyList<Gta6Placement> way)
    {
        int frames = project.LastFrame + 1;
        var tracks = new List<Gta6AnimationTrack>();
        var values = new List<Vector4[]>();
        void Add(uint bone, uint type, int format, IEnumerable<Vector4> frameValues)
        {
            tracks.Add(new Gta6AnimationTrack(bone, type, format));
            values.Add([.. frameValues]);
        }
        // A vehicle's other bones are the game's to move: its wheels, its steering.
        foreach (var (bone, rotation, translation) in parts.Tracks(thing, frames, all: thing.Kind != Gta6ObjectKind.Vehicle))
        {
            Add(GtaHash.Joaat(bone), Gta6ClipMatch.BoneRotation, Gta6AnimationTrack.QuaternionFormat, Gta6PedClip.Continuous(rotation));
            Add(GtaHash.Joaat(bone), Gta6ClipMatch.BoneTranslation, Gta6AnimationTrack.Vector3Format, translation.Select(place => new Vector4(place, 0)));
        }
        Add(0, Gta6ClipDictionaryWriter.MoverTranslation, Gta6AnimationTrack.Vector3Format, way.Select(place => new Vector4(place.Position, 0)));
        Add(0, Gta6ClipDictionaryWriter.MoverRotation, Gta6AnimationTrack.QuaternionFormat, Gta6PedClip.Continuous(way.Select(place => place.Turn)));
        Add(0, 0xBD8D191D, Gta6AnimationTrack.QuaternionFormat, Enumerable.Repeat(Vector4.UnitW, frames));
        Add(0, 0x60D0644C, Gta6AnimationTrack.FloatFormat, new Vector4[frames]);
        Add(Whole, Share, Gta6AnimationTrack.FloatFormat, Enumerable.Repeat(Vector4.UnitX, frames));
        return new Gta6ClipSource(project.ClipName(thing), project.FramesPerSecond, tracks, values);
    }
}
