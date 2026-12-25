using System.Globalization;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The file that tells the in-game console how an animation of the builder is played, and how its peds and objects stand together
/// (<c>animscene</c>, plugins/larp/larp_scene_file.cpp): a clip only has its own ped or object. One word list per line, in this order:
/// <code>
/// scene 2 &lt;dictionary&gt; &lt;frames per second&gt; &lt;frames&gt;
/// plays &lt;play&gt; &lt;task&gt; &lt;limbs&gt; &lt;physics&gt; &lt;body mask&gt; &lt;speed&gt; &lt;seconds in&gt; &lt;seconds out&gt;    the game's play call
/// walks &lt;metres per second&gt;                          how fast the first ped's clip goes ahead; without it, it stays on the spot
/// around &lt;object&gt;                                    what the scene is put around; without it, the first ped as it stands
/// middle &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;heading&gt;                    the scene's middle, on the ground
/// vehicle|prop &lt;name&gt; &lt;clip&gt; &lt;model&gt; [world] [high]  world: the nearest one that is there; high: it starts in the air
/// engine &lt;metres per second&gt;                         the engine of the vehicle above runs, and it is that fast at the end
/// at &lt;frame&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;qx&gt; &lt;qy&gt; &lt;qz&gt; &lt;qw&gt;          where the object above is, and between two such frames on the way
/// held &lt;from&gt; &lt;to&gt; &lt;name&gt; &lt;bone&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;qx&gt; &lt;qy&gt; &lt;qz&gt; &lt;qw&gt;   what carries it in these frames, and how it is on that bone
/// weapon &lt;hash&gt; [&lt;dictionary&gt; &lt;effect&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt;]   the prop above is the weapon the game gives by that hash; one that shoots has its flash and where its muzzle is
/// shot &lt;frame&gt; [&lt;damage&gt;]                             the weapon above shoots; with a damage a real bullet flies, else there is only the flash
/// ped &lt;name&gt; &lt;clip&gt; &lt;model&gt; stands|climbs &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;heading&gt;
/// ped &lt;name&gt; &lt;clip&gt; &lt;model&gt; sits &lt;object&gt; &lt;seat bone&gt; [seat number]
/// needs &lt;name&gt; [&lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;heading&gt;]                a box: something of the world has to be there. With numbers it is what the
///                                                    first ped looks at: the point it sees, and the heading in which one faces that side squarely
/// effect &lt;name&gt; &lt;dictionary&gt; &lt;effect&gt; &lt;from&gt; &lt;to&gt; &lt;scale&gt; &lt;on&gt; &lt;bone&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;qx&gt; &lt;qy&gt; &lt;qz&gt; &lt;qw&gt;
/// camera &lt;name&gt;
/// view &lt;frame&gt; &lt;x&gt; &lt;y&gt; &lt;z&gt; &lt;qx&gt; &lt;qy&gt; &lt;qz&gt; &lt;qw&gt; &lt;degrees&gt;   what the camera above sees, and between two such frames on the way
/// cut &lt;frame&gt; &lt;camera&gt;                               what the scene is seen through from there on: until the first, the player's own camera
/// </code>
/// A dash is none; an effect that has no last frame ends by itself, and a cut without a camera is to the player's own. A camera that isn't
/// turned looks ahead, and its degrees are those from the lower edge of the picture to the upper one. Places are metres to the right, ahead and up of what the scene is
/// around, by its heading at the start. What moves by a clip is at its place in the clip's first frame, and goes on from there. A ped's place is
/// <see cref="Gta6TargetSkeleton.StandardHeight"/> over what it stands on, whatever its size: the game adds that. What is on something is placed
/// from there. The first ped is the player.
/// </summary>
public static class Gta6SceneFile
{
    const int Version = 2;
    const string None = "-";

    // What is less than this over the ground, in metres, stands on it.
    const float LeastHigh = 0.3f;

    // How much of the way out of a side has to be level for it to be one that a ped can stand before, as the plugin has it.
    const float LeastUpright = 0.85f;

    /// <summary>The seats' numbers in the game's scripts, by their bones. A ped is attached to another seat's bone.</summary>
    static readonly Dictionary<string, int> SeatNumbers = new(StringComparer.Ordinal)
    {
        ["seat_dside_f"] = -1, ["seat_f"] = -1, ["seat_pside_f"] = 0, ["seat_r"] = 0, ["seat_dside_r"] = 1, ["seat_pside_r"] = 2,
        ["seat_dside_r1"] = 3, ["seat_pside_r1"] = 4, ["seat_dside_r2"] = 5, ["seat_pside_r2"] = 6, ["seat_dside_r3"] = 7, ["seat_pside_r3"] = 8,
    };

    public static string PathOf(string modsFolder, string dictionary) => Path.Combine(Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.Scenes), dictionary + ".txt");

    public static string Write(Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        var scene = new Gta6Scene(project, assets);
        var (first, play) = (project.Peds[0], project.Play);
        var around = project.Objects.FirstOrDefault(thing => thing.InWorld) ?? (first.SeatOf is { } taken ? project.Object(taken) : null);
        var anchor = around != null ? Upright(scene.Place(around, 0)) : first.Standing;
        var text = new StringBuilder();
        void Line(params object[] words) => text.Append(string.Join(' ', words.Select(Word))).Append('\n');
        void Standing(Gta6Placement place, params object[] words) =>
            Line([.. words, place.Position.X, place.Position.Y, place.Position.Z, MathF.IEEERemainder(2 * MathF.Atan2(place.Turn.Z, place.Turn.W) * 180 / MathF.PI, 360)]);
        // A camera that sees little and turns slowly would tremble with the few digits that do for other things.
        object[] Seen(Gta6CameraView view) => [.. Numbers(anchor.Undo(view.Place).InGame).Append(view.FieldOfView).Select(number => (object)(Math.Round((float)number, 6) + 0.0))];
        string Clip(Gta6ScenePart part) => project.PlaysClip(part) ? project.ClipName(part) : None;

        Line("scene", Version, project.DictionaryName, project.FramesPerSecond, project.LastFrame + 1);
        Line("plays", play.Flags.Play, play.Flags.Task, play.Flags.Limbs, play.Flags.Physics, play.Mask ?? None, play.Speed, play.BlendIn, play.BlendOut);
        if (Speed(scene, first, assets.Skeleton(first.Female).Root) is var speed and > 0)
            Line("walks", speed);
        if (around != null)
            Line("around", around.Name);
        Standing(anchor.Undo(new Gta6Placement(Gta6Scene.OnGround, Quaternion.Identity)).InGame, "middle");
        foreach (var thing in project.Objects.Where(thing => thing.Kind != Gta6ObjectKind.Box))
        {
            bool drives = thing.Kind == Gta6ObjectKind.Vehicle;
            bool high = drives && !thing.InWorld && scene.Place(thing, 0).Position.Z + assets.Model(thing).Low.Z > Gta6Scene.Ground + LeastHigh;
            Line([drives ? "vehicle" : "prop", thing.Name, Clip(thing), thing.Model!, .. thing.InWorld ? new object[] { "world" } : [], .. high ? new object[] { "high" } : []]);
            if (thing.EngineOn)
                Line("engine", EndSpeed(scene, thing));
            var carried = Carried(project, thing);
            foreach (var (frame, place) in Changes(frame => Numbers(anchor.Undo(scene.Place(thing, frame)).InGame), project.LastFrame,
                frame => carried.Any(hold => hold.From < frame && frame < hold.To)))
                Line("at", frame, place);
            foreach (var hold in carried)
                Line(["held", hold.From, hold.To, hold.On!, BoneWord(hold.Spot), .. Numbers(OnBone(project, hold.On!, new Gta6Placement(hold.Point, hold.Turn)))]);
            if (assets.Model(thing).Weapon is { } weapon)
                foreach (object[] words in Shooting(thing, weapon, project.LastFrame))
                    Line(words);
        }
        foreach (var ped in project.Peds)
        {
            object[] words = ["ped", ped.Name, Clip(ped), ped.Female ? Gta6PedAssembly.LuciaModel : Gta6PedAssembly.JasonModel];
            if (ped.SeatOf is { } on)
            {
                Line([.. words, "sits", on, BoneWord(ped.Seat), .. SeatNumbers.TryGetValue(ped.Seat!, out int number) ? new object[] { number } : []]);
                continue;
            }
            var begins = scene.Begins(ped);
            Standing(anchor.Undo(begins with { Position = begins.Position + new Vector3(0, 0, Gta6Scene.Ground + Gta6TargetSkeleton.StandardHeight) }).InGame, [.. words, ped.Climbs ? "climbs" : "stands"]);
        }
        var boxes = project.Objects.Where(thing => thing.Kind == Gta6ObjectKind.Box)
            .Select(box => (box.Name, Side: around == null ? SideSeen(anchor.Undo(scene.Place(box, 0)), assets.Model(box)) : null)).ToArray();
        float? nearest = boxes.Max(box => box.Side?.Position.Y);
        foreach (var (name, side) in boxes)
        {
            if (side is { } seen && seen.Position.Y == nearest)
                Standing(seen.InGame, "needs", name);
            else
                Line("needs", name);
        }
        foreach (var effect in project.Effects.Where(effect => effect.From <= project.LastFrame))
        {
            var (dictionary, name) = effect.Plays;
            Line(["effect", effect.Name, dictionary, name, effect.From, (object?)scene.StopFrame(effect) ?? None, effect.Scale, effect.On ?? None, BoneWord(effect.Spot),
                .. Numbers(effect.On == null ? anchor.Undo(scene.Place(effect, effect.From)).InGame : OnBone(project, effect.On, effect.Placed))]);
        }
        var cuts = project.Cuts.Where(cut => cut.Key <= project.LastFrame).ToArray();
        foreach (var camera in project.Cameras.Where(camera => cuts.Any(cut => cut.Value == camera.Name)))
        {
            Line("camera", camera.Name);
            foreach (var (frame, seen) in Changes(frame => Seen(scene.View(camera, frame)), project.LastFrame, _ => false))
                Line("view", frame, seen);
        }
        foreach (var (frame, camera) in cuts)
            Line("cut", frame, camera ?? None);
        return text.ToString();
    }

    /// <summary>A dictionary's scene file that came from elsewhere, such as in a package. Says so when it is another one's, or for a newer console.</summary>
    internal static string Read(byte[] file, string dictionary)
    {
        string text = Encoding.UTF8.GetString(file);
        if (text.Split('\n', 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["scene", var number, var of, ..] || of != dictionary || !int.TryParse(number, out int version))
            throw new InvalidDataException($"The scene file that came with {dictionary} is not made for it.");
        return version <= Version ? text : throw new NotSupportedException($"The scene of {dictionary} was made with a newer OpenSix, and needs one.");
    }

    /// <summary>Puts a dictionary's scene file into a mods folder, or takes it out without one.</summary>
    internal static void Install(string modsFolder, string dictionary, string? scene)
    {
        string path = PathOf(modsFolder, dictionary);
        if (scene == null)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, scene);
    }

    // How fast a ped goes from where it starts to where it ends, as its clip's mover carries it (Gta6MoverTravel).
    static float Speed(Gta6Scene scene, Gta6ScenePed ped, int root)
    {
        int last = scene.Project.LastFrame;
        if (!ped.Acts || ped.SeatOf != null || last == 0)
            return 0;
        var way = scene.Bones(ped, last).Position[root] - scene.Bones(ped, 0).Position[root];
        float far = new Vector2(way.X, way.Y).Length();
        return far >= Gta6MoverTravel.LeastTravel ? far * scene.Project.FramesPerSecond / last : 0;
    }

    // How fast an object goes ahead in the last frame, as its own front has it.
    static float EndSpeed(Gta6Scene scene, Gta6SceneObject thing)
    {
        int last = scene.Project.LastFrame;
        if (last == 0)
            return 0;
        var (before, end) = (scene.Place(thing, last - 1), scene.Place(thing, last));
        return end.Undo(before.Position).Y * scene.Project.FramesPerSecond;
    }

    // Where one who stands at the origin and looks to -Y sees an upright side of a box, turned as if they faced it squarely; null when
    // they don't. They look straight ahead, or at the middle of what is lower or higher than that.
    static Gta6Placement? SideSeen(Gta6Placement place, Gta6SceneModel box)
    {
        var (half, middle, back) = ((box.High - box.Low) / 2, place.Apply((box.Low + box.High) / 2), Quaternion.Conjugate(place.Turn));
        float high = Vector3.Dot(Vector3.Abs(Vector3.Transform(Vector3.UnitZ, back)), half);
        var eye = new Vector3(0, 0, MathF.Abs(middle.Z) <= high ? 0 : middle.Z);
        var (from, way) = (Vector3.Transform(eye - middle, back), Vector3.Transform(-Vector3.UnitY, back));
        // What is between the two sides of each axis at once is in the box; one who starts in it sees none.
        var (enters, leaves, side) = (0f, float.PositiveInfinity, Vector3.Zero);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            float speed = Vector3.Dot(way, axis), start = Vector3.Dot(from, axis);
            // (By its sign even when it is 0: a look along two sides is between them all the way or never.)
            var first = float.IsNegative(speed) ? axis : -axis;
            float reach = Vector3.Dot(half, first), near = (reach - start) / speed;
            if (near > enters)
                (enters, side) = (near, first);
            leaves = MathF.Min(leaves, (-reach - start) / speed);
        }
        if (side == Vector3.Zero || enters > leaves)
            return null;
        var normal = Vector3.Transform(side, place.Turn);
        return new Vector2(normal.X, normal.Y).Length() < LeastUpright ? null
            : new(eye with { Y = -enters }, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(-normal.X, normal.Y)));
    }

    // A place with the heading alone: what the scene is around may lie askew in the game.
    static Gta6Placement Upright(Gta6Placement place) => place with { Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Gta6MoverTravel.Heading(place.Turn) ?? 0) };

    // The holds in which the game carries an object by itself: on a ped's bone or on another object, once it has come right there. What
    // else has it leaves it at a place of the scene.
    static Gta6ObjectHold[] Carried(Gta6AnimationProject project, Gta6SceneObject thing) => [.. thing.Holds
        .Where(hold => hold.On is { } on && project.Part(on) is Gta6ScenePed && hold.Spot != null || hold.On is { } other && project.Object(other) is { Kind: not Gta6ObjectKind.Box })
        .Select(hold => hold with { From = hold.Settled, To = Math.Min(hold.To, project.LastFrame) }).Where(hold => hold.From <= hold.To)];

    // How what is on a bone is placed there in the game's axes: a ped's bones have the same in a scene, objects face the other way.
    static Gta6Placement OnBone(Gta6AnimationProject project, string on, Gta6Placement place) => project.Ped(on) != null
        ? place with { Turn = Quaternion.Normalize(place.Turn * Gta6SceneModel.Facing) } : place.InGame;

    // What the game is told of a weapon beside where it is.
    static IEnumerable<object[]> Shooting(Gta6SceneObject thing, Gta6SceneWeapon weapon, int last)
    {
        const float LeastDamage = 1;
        string spec = $"0x{weapon.Spec:X8}";
        var shots = thing.Shots.Where(shot => shot.Frame <= last).ToArray();
        if (!weapon.Shoots || shots.Length == 0)
            return [["weapon", spec]];
        var muzzle = new Gta6Placement(weapon.Muzzle!.Value, Quaternion.Identity).InGame.Position;
        return [["weapon", spec, Gta6SceneWeapon.Flashes, weapon.Flash!, muzzle.X, muzzle.Y, muzzle.Z],
            .. shots.Select(shot => shot.IsReal ? new object[] { "shot", shot.Frame, (int)MathF.Round(Math.Max(LeastDamage, weapon.Damage ?? LeastDamage)) } : ["shot", shot.Frame])];
    }

    // What is written of each frame, without those left out and those that say what the frames before and after them do.
    static IEnumerable<(int Frame, string Numbers)> Changes(Func<int, object[]> numbersAt, int last, Func<int, bool> leftOut)
    {
        var frames = Enumerable.Range(0, last + 1).Where(frame => !leftOut(frame)).Select(frame => (Frame: frame, Numbers: string.Join(' ', numbersAt(frame).Select(Word)))).ToArray();
        bool Same(int one, int other) => one >= 0 && (other == frames.Length || frames[one].Numbers == frames[other].Numbers);
        return frames.Where((_, i) => i == 0 || !Same(i - 1, i) || !Same(i, i + 1));
    }

    static object[] Numbers(Gta6Placement place) => [place.Position.X, place.Position.Y, place.Position.Z, place.Turn.X, place.Turn.Y, place.Turn.Z, place.Turn.W];

    // Never -0.
    static string Word(object word) => Convert.ToString(word is float number ? MathF.Round(number, 4) + 0f : word, CultureInfo.InvariantCulture)!;

    // The game knows a bone by its name's hash; one that isn't a word is written as that.
    static string BoneWord(string? bone) => bone == null ? None : bone.Any(char.IsWhiteSpace) ? $"0x{GtaHash.Joaat(bone):X8}" : bone;
}
