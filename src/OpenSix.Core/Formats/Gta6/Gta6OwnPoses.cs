using System.Numerics;
using System.Text.Json;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// How the whole of a ped's body is posed: how each bone is turned from rest, and where the hips are from where the ped stands or sits.
/// How far the ped has come by its keys and which way it has turned are no part of it.
/// </summary>
/// <param name="Leg">The length of the ped's legs. The hips' way goes with it: shorter legs that bend as far bring them down less.</param>
sealed record Gta6BodyPose(Vector3 Hips, float Leg, IReadOnlyDictionary<string, Quaternion> Turns)
{
    /// <summary>The pose that a ped is seen in at a frame, with its hands and feet on what they hold.</summary>
    public static Gta6BodyPose Take(Gta6Scene scene, Gta6ScenePed ped, Gta6TargetSkeleton skeleton, int frame)
    {
        const float Least = 1e-4f;
        var pose = Gta6Scene.RestPose(skeleton);
        scene.Pose(ped, frame, pose);
        var rest = skeleton.RestRotation[skeleton.Root];
        var root = new Gta6Placement(pose[skeleton.Root].Translation - skeleton.RestTranslation[skeleton.Root], pose[skeleton.Root].Rotation * Quaternion.Conjugate(rest));
        var (hips, whole) = Come(ped, root).Undo(root);
        pose[skeleton.Root].Rotation = whole * rest;
        var turns = new Dictionary<string, Quaternion>();
        for (int bone = 0; bone < pose.Length; bone++)
        {
            var turn = Quaternion.Normalize(Quaternion.Conjugate(skeleton.RestRotation[bone]) * pose[bone].Rotation);
            if (Gta6ScenePed.IsPosable(skeleton.Bones[bone]) && new Vector3(turn.X, turn.Y, turn.Z).Length() > Least)
                turns[skeleton.Bones[bone]] = turn;
        }
        return new Gta6BodyPose(hips, LegOf(skeleton), turns);
    }

    /// <summary>Keys the whole body at a frame, where the ped has come to by then: a bone that the pose doesn't turn goes to rest.</summary>
    public void KeyOn(Gta6ScenePed ped, Gta6TargetSkeleton skeleton, int frame)
    {
        var rest = skeleton.RestRotation[skeleton.Root];
        Gta6Placement Of(Vector3 offset, Quaternion turn) => new(offset, rest * turn * Quaternion.Conjugate(rest));
        var now = ped.Sample(Gta6ScenePed.RootBone, frame);
        var come = Come(ped, Of(now.Offset, now.Rotation));
        var (hips, whole) = Of(Hips * LegOf(skeleton) / Leg, TurnOf(Gta6ScenePed.RootBone));
        // One that has come somewhere stays right there, and one that has turned faces right that way.
        if (come.Position != Vector3.Zero)
            hips = new Vector3(0, 0, ped.Climbs ? 0 : hips.Z);
        if (!come.Turn.IsIdentity)
            whole = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -(Gta6MoverTravel.Heading(whole) ?? 0)) * whole;
        (hips, whole) = come.Apply(new Gta6Placement(hips, whole));
        foreach (string bone in Turns.Keys.Where(skeleton.Bones.Contains).Union(ped.Keys.Keys).ToArray())
            ped.SetKey(new Gta6KeyPlace(bone, frame), new Gta6PoseKey(TurnOf(bone)));
        ped.SetKey(new Gta6KeyPlace(Gta6ScenePed.RootBone, frame), new Gta6PoseKey(Quaternion.Normalize(Quaternion.Conjugate(rest) * whole * rest), hips));
    }

    Quaternion TurnOf(string bone) => Turns.TryGetValue(bone, out var turn) ? turn : Quaternion.Identity;

    // From the hip to the ankle, along the bones.
    static float LegOf(Gta6TargetSkeleton skeleton) => new[] { "SKEL_L_Calf", "SKEL_L_Foot" }.Sum(bone => skeleton.RestTranslation[Array.IndexOf(skeleton.Bones, bone)].Length());

    // Where a ped's keys have brought it, and which way they have turned it. Less than a step or a turn is of its pose, such as a lunge.
    static Gta6Placement Come(Gta6ScenePed ped, Gta6Placement root)
    {
        if (ped.SeatOf != null)
            return Gta6Placement.None;
        var way = root.Position with { Z = ped.Climbs ? root.Position.Z : 0 };
        return new Gta6Placement(Gta6MoverTravel.Travels(way) ? way : Vector3.Zero, Gta6MoverTravel.Turned(root.Turn));
    }
}

/// <summary>The poses that the user saved under names, for any animation and any ped. Each is a file in the data folder.</summary>
public static class Gta6OwnPoses
{
    const string Extension = ".o6pose";
    const int Version = 1, LongestName = 40;

    static string Folder => Path.Combine(AppDataFolder.Path, "poses");

    sealed record SavedPose(int Version, float Leg, float[] Hips, Dictionary<string, float[]> Bones);

    static IEnumerable<string> Files => Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder, "*" + Extension).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase) : [];

    /// <summary>All that can be read, by their names.</summary>
    public static IReadOnlyList<Gta6ReadyPose> All
    {
        get
        {
            var poses = new List<Gta6ReadyPose>();
            foreach (string file in Files)
                try
                {
                    poses.Add(Read(file));
                }
                catch (ArgumentException)
                {
                    // One that can't be read leaves the others to choose from. Asked for by its name, it says what is wrong.
                }
            return poses;
        }
    }

    /// <summary>The one of a name, or null.</summary>
    public static Gta6ReadyPose? Find(string name) => FileOf(name) is { } file ? Read(file) : null;

    /// <summary>Whether there is one of a name, even if it can't be read.</summary>
    public static bool Has(string name) => FileOf(name) != null;

    static string? FileOf(string name) => Files.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file).Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the pose that a ped is seen in at a frame.</summary>
    /// <param name="replace">Whether it may take the place of one that has the name.</param>
    public static Gta6ReadyPose Save(Gta6AnimationProject project, Gta6ScenePed ped, int frame, string name, bool replace, Gta6SceneAssets assets)
    {
        name = Checked(name);
        if (frame < 0 || frame > project.LastFrame)
            throw new ArgumentException($"Frame {frame} is not in the animation, which has frames 0 to {project.LastFrame}.");
        string? there = FileOf(name);
        if (there != null && !replace)
            throw new ArgumentException($"There is a pose \"{Path.GetFileNameWithoutExtension(there)}\" already.");
        var pose = Gta6BodyPose.Take(new Gta6Scene(project, assets), ped, assets.Skeleton(ped.Female), frame);
        string file = there ?? Path.Combine(Folder, name + Extension);
        Directory.CreateDirectory(Folder);
        File.WriteAllText(file, JsonSerializer.Serialize(new SavedPose(Version, pose.Leg, [pose.Hips.X, pose.Hips.Y, pose.Hips.Z],
            pose.Turns.ToDictionary(turn => turn.Key, turn => new[] { turn.Value.X, turn.Value.Y, turn.Value.Z, turn.Value.W }))));
        return Read(file);
    }

    public static void Delete(string name) => File.Delete(FileOf(name) ?? throw new ArgumentException($"You have no pose \"{name}\"."));

    static string Checked(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > LongestName || !name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_'))
            throw new ArgumentException($"A pose's name has letters, digits, spaces, - and _, {LongestName} at most.");
        return Gta6ReadyPose.All.All(pose => !pose.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) && Gta6HandPose.Named(name) == null ? name
            : throw new ArgumentException($"\"{name}\" is a pose that comes with OpenSix: choose another name.");
    }

    static Gta6ReadyPose Read(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        SavedPose? saved;
        try
        {
            saved = JsonSerializer.Deserialize<SavedPose>(File.ReadAllText(file));
        }
        catch (JsonException)
        {
            saved = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"The pose \"{name}\" can't be read: {error.Message}");
        }
        if (saved?.Version > Version)
            throw new ArgumentException($"The pose \"{name}\" was saved by a newer OpenSix.");
        static bool Is(float[]? values, int count) => values != null && values.Length == count && values.All(float.IsFinite);
        if (saved is not { Leg: > 0, Hips: { } hips, Bones: { } bones } || !Is(hips, 3) || !bones.Values.All(turn => Is(turn, 4) && turn.Any(value => value != 0)))
            throw new ArgumentException($"The pose \"{name}\" is damaged ({file}).");
        return new Gta6ReadyPose(name, name, null, 0, [], [])
        {
            Own = new Gta6BodyPose(new Vector3(hips), saved.Leg, bones.ToDictionary(turn => turn.Key, turn => Quaternion.Normalize(new Quaternion(turn.Value[0], turn.Value[1], turn.Value[2], turn.Value[3])))),
        };
    }
}
