using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A clip as the Scene Builder poses a ped: for every frame the turn of each of its <c>SKEL_</c> bones from the rest pose,
/// and the root's move. <see cref="KeyOn"/> makes keys of it, to be changed by hand.
/// </summary>
public sealed class Gta6ClipPoses
{
    /// <summary>How near hands and feet stay to a clip when nothing else is asked for, in metres.</summary>
    public const float Accuracy = 0.01f;

    // What the bones that carry a hand are off by adds up to about twice what each is.
    const float Share = 0.5f;

    // A bone that carries little, as a finger's end, is kept as near as one that reaches this far, in metres.
    const float LeastReach = 0.14f;

    // A person's pelvis stays within 4 cm of its place at rest; an animal's clip has it where that animal's is.
    const float MostPelvis = 0.05f;

    readonly Gta6TargetSkeleton skeleton;
    readonly IReadOnlyDictionary<string, Gta6PoseKey[]> bones;
    readonly float framesPerSecond;

    Gta6ClipPoses(Gta6TargetSkeleton skeleton, IReadOnlyDictionary<string, Gta6PoseKey[]> bones, float framesPerSecond, int frames, Gta6Placement stands, bool climbs)
    {
        this.skeleton = skeleton;
        this.bones = bones;
        this.framesPerSecond = framesPerSecond;
        (Frames, Stands, Climbs) = (frames, stands, climbs);
    }

    public int Frames { get; }

    /// <summary>Whether the clip is for a seat: its places are from there and not from the ground.</summary>
    public bool IsSeated => Stands.Position.Z < 0.5f;

    /// <summary>Where the clip has the ped at the first of the frames, in a space that it shares with the clips of who and what is with it.</summary>
    public Gta6Placement Stands { get; }

    /// <summary>Whether the clip takes the ped up or down.</summary>
    public bool Climbs { get; }

    /// <summary>The bones the clip moves.</summary>
    public IEnumerable<string> Bones => bones.Keys;

    /// <summary>Reads a clip's frames <paramref name="from"/> to <paramref name="to"/>, as the clip counts them: all without them.</summary>
    /// <param name="framesPerSecond">The frames wanted per second, whatever the clip has.</param>
    public static Gta6ClipPoses Read(Gta6Clip clip, Gta6TargetSkeleton skeleton, float framesPerSecond, int? from = null, int? to = null)
    {
        int last = clip.FrameCount - 1, first = from ?? 0;
        if (first < 0 || to > last || first > (to ?? last))
            throw new ArgumentException($"{clip.Name} has frames 0 to {last}.");
        float TimeOf(int frame) => frame == 0 ? 0 : frame / clip.FramesPerSecond;
        float begin = TimeOf(first), seconds = (to is { } end ? TimeOf(end) : clip.Duration) - begin;
        int count = (int)MathF.Round(seconds * framesPerSecond) + 1;
        if (count > Gta6AnimationProject.MostFrames)
            throw new ArgumentException($"{clip.Name} is longer than an animation can be: take a part of it.");
        var motion = clip.DecodeMotion();
        var tracks = Gta6ClipMatch.Bind(motion, new Gta6ClipMatch.BoneLookup(skeleton.Bones)).Where(track => Gta6ScenePed.IsPosable(skeleton.Bones[track.Bone])).ToArray();
        var turned = tracks.Where(track => track.Channel == Gta6BoneChannel.Rotation).Select(track => track.Bone).Distinct().ToArray();
        if (turned.Length == 0)
            throw new ArgumentException($"{clip.Name} moves none of a ped's bones.");
        var bones = turned.ToDictionary(bone => skeleton.Bones[bone], _ => new Gta6PoseKey[count]);
        // The clip has its places for the standard body.
        var rest = skeleton.RestRotation.Zip(skeleton.RestTranslation, (rotation, translation) => (Translation: translation / skeleton.Size, Rotation: rotation, Scale: Vector3.One)).ToArray();
        var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[rest.Length];
        // The frames begin where the ped is, wherever the clip has taken it by then. One that the clip takes up or down begins in the air when
        // its mover is higher than that of one who stands: lower ones are given from the seat that the ped goes to.
        var (place, facing) = Gta6MoverTravel.Place(motion, begin);
        bool climbs = MathF.Abs(Gta6MoverTravel.Place(motion, begin + seconds).Position.Z - place.Z) >= Gta6MoverTravel.LeastTravel;
        float over = climbs && begin == 0 ? MathF.Max(0, place.Z - 1) : 0;
        rest.CopyTo(pose, 0);
        Gta6ClipMatch.Sample(motion, tracks, begin, pose);
        var still = (Translation: pose[skeleton.Root].Translation * skeleton.Size, pose[skeleton.Root].Rotation);
        Gta6Placement start = Gta6Placement.None;
        for (int frame = 0; frame < count; frame++)
        {
            rest.CopyTo(pose, 0);
            Gta6MoverTravel.Sample(motion, tracks, frame == 0 ? begin : begin + frame / framesPerSecond, pose, skeleton.Size);
            if (frame == 0 && Array.IndexOf(skeleton.Bones, "SKEL_Pelvis") is >= 0 and var pelvis && Vector3.Distance(pose[pelvis].Translation, rest[pelvis].Translation) > MostPelvis)
                throw new ArgumentException($"{clip.Name} is made for another body than a person's.");
            foreach (int bone in turned)
            {
                var (translation, rotation, _) = pose[bone];
                if (bone == skeleton.Root)
                {
                    if (frame == 0)
                    {
                        var turn = Quaternion.Normalize(rotation * Quaternion.Conjugate(still.Rotation));
                        start = new Gta6Placement(translation - Vector3.Transform(still.Translation, turn), turn);
                    }
                    var placed = new Gta6Placement(start.Undo(translation), Quaternion.Conjugate(start.Turn) * rotation);
                    (translation, rotation) = Gta6PedClip.FaceBack(placed.Position, placed.Turn);
                }
                bones[skeleton.Bones[bone]][frame] = new Gta6PoseKey(Gta6KeyTracks.Unit(Quaternion.Conjugate(rest[bone].Rotation) * rotation),
                    bone == skeleton.Root ? translation - skeleton.RestTranslation[bone] + new Vector3(0, 0, over) : Vector3.Zero);
            }
        }
        return new Gta6ClipPoses(skeleton, bones, framesPerSecond, count, new Gta6Placement(new Vector3(-place.X, -place.Y, place.Z - over), facing), climbs);
    }

    /// <summary>
    /// The frames that one round of a movement takes that goes on and on, such as two steps of a walk: the first time after which
    /// the body is as it was at the start. Null when it never is.
    /// </summary>
    public int? Cycle()
    {
        // A round has at least two steps in it, the quickest of a sprint; and what is as it was differs far less than the movement does.
        const float Least = 0.35f, Same = 0.12f;
        var reach = Reach();
        var turned = bones.Select(item => (Frames: item.Value, Reach: reach[Array.IndexOf(skeleton.Bones, item.Key)])).ToArray();
        float[] off = [.. Enumerable.Range(0, Frames).Select(frame => turned.Sum(bone => (1 - MathF.Abs(Quaternion.Dot(bone.Frames[0].Rotation, bone.Frames[frame].Rotation))) * bone.Reach * bone.Reach))];
        float usual = off.Average();
        for (int frame = Math.Max(1, (int)MathF.Ceiling(Least * framesPerSecond)); usual > 0 && frame < Frames; frame++)
            if (off[frame] < Same * usual && off[frame] <= off[frame - 1] && (frame + 1 == Frames || off[frame] <= off[frame + 1]))
                return frame;
        return null;
    }

    /// <summary>Poses the clip's bones at a time of a movement that goes on and on, on the spot: without how far it takes the ped.</summary>
    public void PoseOnTheSpot(float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        int last = Math.Max(1, Frames - 1);
        frame %= last;
        int before = (int)frame, after = Math.Min(before + 1, Frames - 1);
        foreach (var (bone, frames) in bones)
        {
            int index = Array.IndexOf(skeleton.Bones, bone);
            var (from, to) = (frames[before], frames[after]);
            pose[index].Rotation = skeleton.RestRotation[index] * Quaternion.Slerp(from.Rotation, to.Rotation, frame - before);
            if (index == skeleton.Root)
                pose[index].Translation = skeleton.RestTranslation[index] + Vector3.Lerp(from.Offset, to.Offset, frame - before) - frames[0].Offset with { Z = 0 }
                    - (frames[^1].Offset - frames[0].Offset) with { Z = 0 } * (frame / last);
        }
    }

    /// <summary>
    /// Keys the poses on a ped from a frame on, with as few keys as keep its hands and feet about as near to the clip as asked for.
    /// They replace the keys these bones have there, and a ped that has moved by then goes on from where it is. Returns the
    /// number of keys made.
    /// </summary>
    /// <param name="accuracy">Metres.</param>
    /// <param name="only">The bones to key; all the clip moves when null.</param>
    /// <param name="start">Where the ped begins the clip, from where it stands or sits; without it <see cref="StartOf"/>.</param>
    public int KeyOn(Gta6ScenePed ped, int at, float accuracy = Accuracy, IReadOnlySet<string>? only = null, Gta6Placement? start = null)
    {
        var begins = start ?? StartOf(ped, at);
        var reach = Reach();
        var fitted = bones.Where(item => only?.Contains(item.Key) != false).AsParallel().Select(item =>
        {
            var frames = item.Key == Gta6ScenePed.RootBone ? From(begins, item.Value) : item.Value;
            float degrees = accuracy * Share / reach[Array.IndexOf(skeleton.Bones, item.Key)] * (180 / MathF.PI);
            return (Bone: item.Key, End: frames[^1], Keys: Gta6KeyCurve.Fit(frames, degrees, accuracy * Share));
        }).ToArray();
        foreach (var (bone, end, keys) in fitted)
        {
            int[] had = ped.Keys.TryGetValue(bone, out var track) ? [.. track.Keys] : [];
            ped.RemoveKeys(had.Where(frame => frame >= at && frame < at + Frames).Select(frame => new Gta6KeyPlace(bone, frame)));
            if (Frames == 1)
            {
                ped.SetKey(new Gta6KeyPlace(bone, at), end);
                continue;
            }
            // What it did before goes over into the clip without a stop, and a bone the clip keeps still stays so to its end.
            if (had.LastOrDefault(frame => frame < at, -1) is >= 0 and var before && new Gta6KeyPlace(bone, before) is var place)
                ped.SetKey(place, ped.KeyAt(place)! with { Ease = Gta6KeyEase.Flow });
            if (keys.Count == 1 && had.Length > 0 && had[^1] >= at + Frames)
                keys.Add(Frames - 1, end with { Ease = Gta6KeyEase.Flow });
            foreach (var (frame, key) in keys)
                ped.SetKey(new Gta6KeyPlace(bone, at + frame), key);
        }
        return Frames == 1 ? fitted.Length : fitted.Sum(item => item.Keys.Count);
    }

    /// <summary>
    /// Where a ped begins the clip that is keyed on it from a frame on, from where it stands or sits: where it has come to by then, and the way it
    /// has turned to. One that sits or has not moved before begins it right there.
    /// </summary>
    public Gta6Placement StartOf(Gta6ScenePed ped, int at)
    {
        if (ped.SeatOf != null || IsSeated || !ped.MovesBefore(at) || !bones.TryGetValue(Gta6ScenePed.RootBone, out var poses))
            return Gta6Placement.None;
        var now = ped.Sample(Gta6ScenePed.RootBone, at);
        var turn = ped.TurnedBy(skeleton, at);
        var from = poses[0].Offset;
        return new Gta6Placement(now.Offset with { Z = ped.Climbs ? now.Offset.Z : from.Z } - Vector3.Transform(from, turn), turn);
    }

    // The root's poses of a ped that begins them at another place.
    Gta6PoseKey[] From(Gta6Placement start, Gta6PoseKey[] poses)
    {
        if (start == Gta6Placement.None)
            return poses;
        var rest = skeleton.RestRotation[skeleton.Root];
        return [.. poses.Select(pose => new Gta6PoseKey(Gta6KeyTracks.Unit(Quaternion.Conjugate(rest) * start.Turn * rest * pose.Rotation), start.Apply(pose.Offset)))];
    }

    // How far from each bone the farthest one is that it carries, in metres: how much a turn of it moves.
    float[] Reach()
    {
        var (_, position) = Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation);
        var reach = Enumerable.Repeat(LeastReach, position.Length).ToArray();
        for (int bone = 0; bone < position.Length; bone++)
            if (Gta6ScenePed.IsPosable(skeleton.Bones[bone]))
                for (int carrier = skeleton.Parents[bone]; carrier >= 0; carrier = skeleton.Parents[carrier])
                    reach[carrier] = Math.Max(reach[carrier], Vector3.Distance(position[carrier], position[bone]));
        return reach;
    }
}
