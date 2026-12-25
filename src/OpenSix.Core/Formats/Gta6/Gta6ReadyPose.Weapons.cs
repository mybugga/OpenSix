using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// Poses with a weapon: the game's own, as its police stand at the start of a clip.
public sealed partial record Gta6ReadyPose
{
    /// <summary>The clip dictionary that has the pose, with * for the m or f of whom it is for, and the clip; null for a pose that is made here.</summary>
    (string Dictionary, string Clip)? Taken { get; init; }

    /// <summary>Whether a pose of this name is one of the game's, which is read from there and takes a moment the first time.</summary>
    public static bool IsTaken(string? name) => All.Any(pose => pose.Name == name && pose.Taken != null);

    static Gta6ReadyPose WithWeapon(string name, string title, string dictionary, string clip) => new(name, title, null, 0, [], []) { Taken = ("gameplay@ai_combat@" + dictionary, clip) };

    void Take(Gta6AnimationProject project, Gta6ScenePed ped, int frame, Gta6SceneAssets assets)
    {
        if (assets.Clips == null)
            throw new ArgumentException($"The pose {Name} is one of the game's, and there are no clips to take it from here.");
        var skeleton = assets.Skeleton(ped.Female);
        var (dictionary, name) = Taken!.Value;
        var clip = Gta6ClipLibrary.Choose(assets.Clips(dictionary.Replace("*", ped.Female ? "f" : "m"), ped.Female), name);
        var posed = WhereItIs(ped, skeleton, frame);
        Gta6ClipPoses.Read(clip, skeleton, project.FramesPerSecond, 0, 0).KeyOn(posed, frame);
        var scene = new Gta6Scene(project, assets);
        if (scene.GripIn(ped, Gta6HandPose.RightHand, frame) is { } grip && Gta6ClipMatch.PlaceOf(clip, "WH_R_Hand", skeleton.Size) is { } place)
        {
            // The weapon stays as the clip has one, and the hand goes to where it is on its grip then.
            var (rotation, position) = scene.Bones(posed, frame);
            int hand = Array.IndexOf(skeleton.Bones, Gta6HandPose.RightHand);
            var wrist = new Gta6Placement(position[hand], rotation[hand]).Apply(place).Apply(grip.Undo(Gta6Placement.None));
            scene.Reach(posed, Gta6HandPose.RightHand, frame, wrist.Position, turn: wrist.Turn);
        }
        foreach (string bone in Turned.Where(skeleton.Bones.Contains).Union(ped.Keys.Keys).Where(bone => bone != Gta6ScenePed.RootBone).ToArray())
            ped.SetKey(new Gta6KeyPlace(bone, frame), Gta6PoseKey.Rest);
        ped.PastePose(posed.CopyPose(frame), frame);
    }

    // The ped with no more than where it has come to by a frame. Its hips may have turned there in a pose before, as they do to aim, and that is no turn
    // of the ped; and one that is still where it was put takes the pose right there.
    static Gta6ScenePed WhereItIs(Gta6ScenePed ped, Gta6TargetSkeleton skeleton, int frame)
    {
        const float MostOfHips = 75 * MathF.PI / 180;
        var bare = new Gta6ScenePed { Name = ped.Name, Female = ped.Female, SeatOf = ped.SeatOf, Seat = ped.Seat, Climbs = ped.Climbs };
        if (!ped.Keys.TryGetValue(Gta6ScenePed.RootBone, out var way) || way.Keys[0] >= frame)
            return bare;
        var now = ped.Sample(Gta6ScenePed.RootBone, frame);
        bool IsHere(Vector3 offset) => new Vector2(offset.X - now.Offset.X, offset.Y - now.Offset.Y).Length() < Gta6MoverTravel.LeastTravel;
        float Heading(int at) => ped.TurnedBy(skeleton, at) is var turn ? 2 * MathF.Atan2(turn.Z, turn.W) : 0;
        bool FacesAsNow(int at) => MathF.Abs(MathF.IEEERemainder(Heading(frame) - Heading(at), 2 * MathF.PI)) < MostOfHips;
        int[] here = [.. way.Keys.Where(key => key < frame).Reverse().TakeWhile(key => IsHere(way[key].Offset) && FacesAsNow(key))];
        if (here.Length > 0 && here[^1] == way.Keys[0] && IsHere(Vector3.Zero))
            return bare;
        if (here.Length > 0)
            now = now with { Rotation = way[here[^1]].Rotation };
        bare.SetKey(new Gta6KeyPlace(Gta6ScenePed.RootBone, way.Keys[0]), way.Values[0]);
        bare.SetKey(new Gta6KeyPlace(Gta6ScenePed.RootBone, frame), now);
        return bare;
    }
}
