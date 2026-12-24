using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

// The Animation Builder from the command line: makes and changes animation projects (.o6anim), or the animation in an open
// Animation Builder window, where its user sees each change. Answers are JSON, for scripts and AIs.
static partial class Gta6Cli
{
    const string AnimationsUsage = """
        Animation Builder: <anim> is an animation project (.o6anim), or "live" for the open Animation Builder window. Changes
        to a live animation show in the window at once, as steps its user can undo. Answers are JSON.
        opensix gta6 anim-help                            how to make an animation with these, with the edits' JSON and examples
        opensix gta6 anim-windows                         the open Animation Builder windows
        opensix gta6 anim-new <file.o6anim> [--name <name>] [--ped jason|lucia] [--last-frame 60] [--fps 30] [--steps on|off]
        opensix gta6 anim-set <anim> [--name <name>] [--ped jason|lucia] [--last-frame <n>] [--fps <n>] [--steps on|off]
                                                          change the settings; --steps marks where the feet come down
        opensix gta6 anim-bones [--ped jason|lucia] [--filter <text>] [--game <game>]
                                                          the bones that can be posed: parent, place, and where each axis points
        opensix gta6 anim-show <anim> [--frame <n>] [--game <game>]
                                                          the settings and keys, with --frame also where every bone is then
        opensix gta6 anim-key <anim> <bone> <frame> [--turn <x,y,z>] [--turn-by <x,y,z>] [--aim <direction>] [--place <x,y,z>]
                                [--ease smooth|linear|hold] [--game <game>]
                                                          key a bone: turned from its rest pose, turned further, or pointed
                                                          up, down, left, right, forward, back or along x,y,z; --place moves
                                                          ROOT (metres). Without any, it is keyed as it stands.
        opensix gta6 anim-delete <anim> [--bones <a,b>] [--from <frame>] [--to <frame>] [--game <game>]
        opensix gta6 anim-move <anim> <frames> [--bones <a,b>] [--from <frame>] [--to <frame>] [--game <game>]
                                                          delete keys, or move them by a number of frames
        opensix gta6 anim-copy <anim> <from frame> <to frame> [--bones <a,b>] [--game <game>]
                                                          key the pose of one frame at another
        opensix gta6 anim-apply <anim> <edits.json|-> [--game <game>]
                                                          make a list of edits, all or none (- reads them from the input)
        opensix gta6 anim-view <anim> <out.png> [--frames <0,15,30>] [--views <front,left,...>] [--size 400] [--game <game>]
                                                          draw the poses: a column for each frame, a row for each view
                                                          (front, back, left, right, top, quarter)
        opensix gta6 anim-build <anim> [--out <name.zcd>] [--install] [--game <game>]
                                                          make the clip, and install it (restart the game to load it)
        opensix gta6 anim-installed [--game <game>]       the installed clip dictionaries
        opensix gta6 anim-uninstall <dictionary> [--game <game>]
                                                          take one out again (close the game first)
        Only for an open window ("live", or the file it has open):
        opensix gta6 anim-goto <anim> <frame> [--bone <bone>]
        opensix gta6 anim-play <anim>                     also anim-pause, anim-undo and anim-redo
        opensix gta6 anim-save <anim> [--out <file.o6anim>]
        opensix gta6 anim-wait <anim> --since <revision> [--timeout 60]
                                                          wait until the animation has changed after that revision (every
                                                          answer gives the present one), such as by the user
        """;

    const string AnimationsGuide = """
        Making an animation for GTA VI with opensix
        ===========================================
        Work with the user: they open OpenSix > Tools > Animation Builder, and you use "live" as the animation. They see every
        change as you make it, can change it too, and can undo what you did. Without a window, use a file: anim-new makes one.

        A loop that works:
          1. opensix gta6 anim-show live                      settings, keys, the frame and bone the user is at, the revision
          2. opensix gta6 anim-bones --filter arm             names, parents, and where each bone's axes point at rest
          3. opensix gta6 anim-key live L_UpperArm 15 --aim up        or many edits at once with anim-apply
          4. opensix gta6 anim-view live pose.png --frames 0,15,30 --views front,left        then look at the picture
          5. opensix gta6 anim-play live                      show the user
          6. opensix gta6 anim-wait live --since 12           wait for the user's own changes, then read them ("changedBy")
        Ask the user before anim-build --install: it changes their mods folder.

        Space: metres, Z up. The ped faces -Y, so its left is +X. The origin is near its hips; its feet are about 1 m below.
        Bones: SKEL_ may be left out, and "l upper arm" is found too. A bone carries the bones after it, so pose from the
        body outwards: Spine, Clavicle, UpperArm, Forearm, Hand. ROOT carries everything; Pelvis the legs.
        Turns: degrees about the bone's own X, Y and Z, from its rest pose. --aim is easier for limbs: it points the bone
        (UpperArm: towards the elbow) in a direction of the ped's. Use --turn-by afterwards to twist or correct.
        Keys: a bone moves between its keys only. Key it as it stands (anim-key with no turn) at the frame a movement starts,
        then its new pose where the movement ends. Before its first key a bone has that key's pose, so key the rest pose
        (--turn 0,0,0) at frame 0 first. Ease is how a bone leaves a key: smooth, linear or hold.
        Loops: anim-copy live 0 60 makes the last frame the same as the first.
        Travel: --place on ROOT moves the ped; the game then moves the ped itself along. Bend the knees with ROOT lowered.

        Edits for anim-apply (one undo step, all or none):
          [
            {"op":"set","name":"wave","lastFrame":60,"fps":30,"ped":"jason","footsteps":true},
            {"op":"key","bone":"L_UpperArm","frame":0,"turn":[0,0,0]},
            {"op":"key","bone":"L_UpperArm","frame":15,"aim":"0.6,0,0.8","ease":"smooth"},
            {"op":"key","bone":"L_Forearm","frame":20,"turnBy":[0,0,25]},
            {"op":"key","bone":"ROOT","frame":30,"place":[0,-0.5,0]},
            {"op":"copy","from":0,"to":60,"bones":["L_UpperArm"]},
            {"op":"move","by":5,"from":15,"to":20,"bones":["L_Forearm"]},
            {"op":"delete","from":50,"to":59}
          ]
        """;

    static readonly JsonSerializerOptions AnswerJson = new(Gta6AnimationEdit.Json) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // An animation to work on: the project in a file, or in an open window (then the file may be null).
    sealed record OpenAnimation(Gta6AnimationProject Project, string? File, string? Pipe, Gta6LiveState? State);

    static OpenAnimation FindAnimation(string target)
    {
        var windows = Gta6AnimationLive.Windows();
        if (target.Equals("live", StringComparison.OrdinalIgnoreCase))
            return windows.Count switch
            {
                1 => Live(windows[0].Pipe, windows[0].State),
                0 => throw new InvalidOperationException("No Animation Builder window is open. Open it in OpenSix under Tools > Animation Builder, or name a project file."),
                _ => throw new InvalidOperationException("Several Animation Builder windows are open: name the file of the one you mean (anim-windows lists them), or have the user close the others."),
            };
        string file = Path.GetFullPath(target);
        // A file that a window has open is changed there: its user would overwrite a change of the file.
        foreach (var (pipe, state) in windows)
            if (state.File != null && Path.GetFullPath(state.File).Equals(file, StringComparison.OrdinalIgnoreCase))
                return Live(pipe, state);
        return new OpenAnimation(Gta6AnimationProject.Load(File.ReadAllText(file)), file, null, null);
    }

    static OpenAnimation Live(string pipe, Gta6LiveState state) => new(Gta6AnimationProject.Load(state.Project), state.File, pipe, state);

    static int AskWindow(string target, Gta6LiveRequest request)
    {
        string pipe = FindAnimation(target).Pipe ?? throw new InvalidOperationException($"No Animation Builder window has {target} open; this command is for an open one.");
        return PrintAnimation(Live(pipe, Gta6AnimationLive.Ask(pipe, request).State!));
    }

    static int EditAnimation(string target, IReadOnlyList<Gta6AnimationEdit> edits, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var animation = FindAnimation(target);
        if (animation.Pipe != null)
            return PrintAnimation(Live(animation.Pipe, Gta6AnimationLive.Ask(animation.Pipe, new Gta6LiveRequest(Gta6LiveCommand.Edit) { Edits = edits }).State!));
        var edited = Gta6AnimationEdit.ApplyAll(animation.Project, edits, Skeletons(options, keys));
        File.WriteAllText(animation.File!, edited.Save());
        return PrintAnimation(animation with { Project = edited });
    }

    static Func<bool, Gta6TargetSkeleton> Skeletons(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var loaded = new Dictionary<bool, Gta6TargetSkeleton>();
        return female => loaded.TryGetValue(female, out var skeleton) ? skeleton : loaded[female] = Gta6TargetSkeleton.From(
            Gta6PedAssembly.LoadBodySkeleton(Folders(options).Game, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody).ToSkeleton());
    }

    static int NewAnimation(string file, Dictionary<string, string> options)
    {
        if (File.Exists(file))
            throw new InvalidOperationException($"{file} exists already: anim-set changes it.");
        var project = new Gta6AnimationProject { Name = Path.GetFileNameWithoutExtension(file) };
        AnimationSettings(options).Apply(project, _ => throw new InvalidOperationException("Settings need no skeleton."));
        File.WriteAllText(file, project.Save());
        return PrintAnimation(new OpenAnimation(project, Path.GetFullPath(file), null, null));
    }

    static Gta6AnimationEdit AnimationSettings(Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Set,
        Name = options.GetValueOrDefault("name"),
        Ped = options.TryGetValue("ped", out var ped) ? CliOptions.Choice<Gta6PlayerPed>("ped", ped) : null,
        LastFrame = options.ContainsKey("last-frame") ? CliOptions.Int(options, "last-frame", 0) : null,
        Fps = options.ContainsKey("fps") ? CliOptions.Float(options, "fps", 0) : null,
        Footsteps = options.GetValueOrDefault("steps") switch { null => null, "on" => true, "off" => false, _ => throw new ArgumentException("--steps is on or off.") },
    };

    static Gta6AnimationEdit KeyEdit(string bone, string frame, Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Key,
        Bone = bone,
        Frame = int.Parse(frame, CultureInfo.InvariantCulture),
        Turn = Vector(options.GetValueOrDefault("turn"), "turn"),
        TurnBy = Vector(options.GetValueOrDefault("turn-by"), "turn-by"),
        Aim = options.GetValueOrDefault("aim"),
        Place = Vector(options.GetValueOrDefault("place"), "place"),
        Ease = options.TryGetValue("ease", out var ease) ? CliOptions.Choice<Gta6KeyEase>("ease", ease) : null,
    };

    static float[]? Vector(string? text, string option)
    {
        if (text == null)
            return null;
        var values = text.Split(',').Select(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : float.NaN).ToArray();
        return values.Length == 3 && values.All(float.IsFinite) ? values : throw new ArgumentException($"--{option} takes three numbers, such as 0,-45,10.");
    }

    static Gta6AnimationEdit KeysEdit(Gta6EditKind kind, Dictionary<string, string> options) => new()
    {
        Op = kind,
        Bones = AnimationBones(options),
        From = options.ContainsKey("from") ? CliOptions.Int(options, "from", 0) : null,
        To = options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null,
    };

    static string[]? AnimationBones(Dictionary<string, string> options) =>
        options.GetValueOrDefault("bones")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static IReadOnlyList<Gta6AnimationEdit> ReadEdits(string file) => Gta6AnimationEdit.Read(file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file));

    // ------------------------------------------------------------------ answers

    static int PrintJson(object value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value, AnswerJson));
        return 0;
    }

    static float[] Rounded(Vector3 value, int digits) => [MathF.Round(value.X, digits) + 0f, MathF.Round(value.Y, digits) + 0f, MathF.Round(value.Z, digits) + 0f];

    static int PrintAnimation(OpenAnimation animation, object? pose = null)
    {
        var project = animation.Project;
        return PrintJson(new
        {
            project.Name,
            Ped = project.Female ? Gta6PlayerPed.Lucia : Gta6PlayerPed.Jason,
            Fps = project.FramesPerSecond,
            project.LastFrame,
            Seconds = MathF.Round(project.Duration, 3),
            Footsteps = project.FootSteps,
            animation.File,
            Live = animation.State is not { } state ? null : new
            {
                state.Revision,
                state.ChangedBy,
                state.Unsaved,
                state.Playing,
                state.Frame,
                Bone = state.Bone is { } bone ? Gta6AnimationEdit.ShortName(bone) : null,
                SelectedKeys = state.SelectedKeys.Select(key => new { Bone = Gta6AnimationEdit.ShortName(key.Bone), key.Frame }),
            },
            KeysAfterLastFrame = project.Keys.Sum(track => track.Value.Keys.Count(frame => frame > project.LastFrame)),
            Keys = project.Keys.ToDictionary(track => Gta6AnimationEdit.ShortName(track.Key), track => track.Value.Select(key => new
            {
                Frame = key.Key,
                Turn = Rounded(Gta6AnimationProject.ToAngles(key.Value.Rotation), 2),
                Place = track.Key == Gta6AnimationProject.RootBone ? Rounded(key.Value.Offset, 4) : null,
                key.Value.Ease,
            })),
            Pose = pose,
        });
    }

    static int ShowAnimation(string target, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var animation = FindAnimation(target);
        if (!options.ContainsKey("frame"))
            return PrintAnimation(animation);
        int frame = CliOptions.Int(options, "frame", 0);
        if (frame < 0 || frame > animation.Project.LastFrame)
            throw new ArgumentException($"--frame is 0 to {animation.Project.LastFrame}.");
        var skeleton = Skeletons(options, keys.Value)(animation.Project.Female);
        var (_, position) = animation.Project.Place(skeleton, frame);
        return PrintAnimation(animation, new
        {
            Frame = frame,
            Bones = Posable(skeleton).ToDictionary(bone => Gta6AnimationEdit.ShortName(skeleton.Bones[bone]), bone => new
            {
                Position = Rounded(position[bone], 3),
                Turn = Rounded(Gta6AnimationProject.ToAngles(animation.Project.Sample(skeleton.Bones[bone], frame).Rotation), 2),
            }),
        });
    }

    static IEnumerable<int> Posable(Gta6TargetSkeleton skeleton) => Enumerable.Range(0, skeleton.Bones.Length).Where(bone => Gta6AnimationProject.IsPosable(skeleton.Bones[bone]));

    static int PrintBones(Dictionary<string, string> options, Rpf9Keys keys)
    {
        bool female = CliOptions.Choice<Gta6PlayerPed>("ped", options.GetValueOrDefault("ped") ?? "jason") == Gta6PlayerPed.Lucia;
        string filter = options.GetValueOrDefault("filter") ?? "";
        var skeleton = Skeletons(options, keys)(female);
        var (rotation, position) = new Gta6AnimationProject().Place(skeleton, 0);
        return PrintJson(Posable(skeleton).Where(bone => skeleton.Bones[bone].Contains(filter, StringComparison.OrdinalIgnoreCase)).Select(bone => new
        {
            Bone = Gta6AnimationEdit.ShortName(skeleton.Bones[bone]),
            Parent = skeleton.Parents[bone] >= 0 ? Gta6AnimationEdit.ShortName(skeleton.Bones[skeleton.Parents[bone]]) : null,
            Position = Rounded(position[bone], 3),
            XAxis = Rounded(Vector3.Transform(Vector3.UnitX, rotation[bone]), 2),
            YAxis = Rounded(Vector3.Transform(Vector3.UnitY, rotation[bone]), 2),
            ZAxis = Rounded(Vector3.Transform(Vector3.UnitZ, rotation[bone]), 2),
        }));
    }

    static int PrintWindows() => PrintJson(Gta6AnimationLive.Windows().Select(window => new
    {
        Gta6AnimationProject.Load(window.State.Project).Name,
        window.State.File,
        window.State.Unsaved,
        window.State.Revision,
    }));

    static int ViewAnimation(string target, string output, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var animation = FindAnimation(target);
        int last = animation.Project.LastFrame;
        var frames = options.GetValueOrDefault("frames")?.Split(',').Select(frame => int.Parse(frame, CultureInfo.InvariantCulture)).ToArray()
            ?? [.. new[] { 0, last / 4, last / 2, last * 3 / 4, last }.Distinct()];
        var views = (options.GetValueOrDefault("views") ?? "front,left").Split(',').Select(view => CliOptions.Choice<Gta6PoseView>("views", view.Trim())).ToArray();
        var picture = new Gta6PosePictureOptions(frames, views, CliOptions.Int(options, "size", 400));
        byte[] png = animation.Pipe != null ? Gta6AnimationLive.Ask(animation.Pipe, new Gta6LiveRequest(Gta6LiveCommand.View) { Picture = picture }).Picture!
            : Gta6PosePicture.Draw(Gta6PedAssembly.LoadDefault(Folders(options).Game, keys.Value, animation.Project.Female, Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile)),
                animation.Project, picture);
        File.WriteAllBytes(output, png);
        return PrintJson(new { Picture = Path.GetFullPath(output), Columns = frames.Select(frame => $"frame {frame}"), Rows = views, Colours = "the ped's left side is blue, its right side red" });
    }

    static int BuildAnimation(string target, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string? output = options.GetValueOrDefault("out");
        bool install = options.ContainsKey("install");
        if (output == null && !install)
            throw new InvalidOperationException("Give --out <name.zcd> to write the clip, --install to add it to the mods folder, or both.");
        var project = FindAnimation(target).Project;
        if (project.Keys.Count == 0)
            throw new InvalidOperationException("The animation has no keys yet.");
        string dictionary = project.DictionaryName;
        var (data, flags, clip) = Gta6AnimationImporter.Build(dictionary, project, Skeletons(options, keys)(project.Female));
        if (output != null)
            File.WriteAllBytes(output, data);
        var log = install ? Gta6AnimationImporter.Install(Folders(options).Mods, keys, dictionary, data, flags, Gta6AnimationImporter.Catalog([clip], "", "")) : null;
        return PrintJson(new
        {
            Dictionary = dictionary, Clip = clip.Name, clip.Frames, Seconds = MathF.Round(clip.Seconds, 3), File = output == null ? null : Path.GetFullPath(output),
            PageFlags = flags.ToString("X16", CultureInfo.InvariantCulture), Installed = install, Log = log,
            Next = install ? "Restart the game; the clip is in the menu under Animations > Addons." : null,
        });
    }

    static int UninstallAnimation(string dictionary, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string mods = Folders(options).Mods;
        var installed = Gta6AnimationImporter.Installed(mods);
        if (!installed.Contains(dictionary))
            throw new InvalidOperationException($"No clip dictionary {dictionary} is installed. Installed: {(installed.Count == 0 ? "none" : string.Join(", ", installed))}.");
        return PrintJson(new { Uninstalled = dictionary, Log = Gta6AnimationImporter.Uninstall(mods, keys, dictionary) });
    }

    static int WaitForAnimation(string target, Dictionary<string, string> options)
    {
        const int Interval = 300;
        int since = CliOptions.Int(options, "since", 0);
        var end = DateTime.UtcNow.AddSeconds(CliOptions.Float(options, "timeout", 60));
        var animation = FindAnimation(target);
        string pipe = animation.Pipe ?? throw new InvalidOperationException($"No Animation Builder window has {target} open.");
        while (animation.State!.Revision <= since && DateTime.UtcNow < end)
        {
            Thread.Sleep(Interval);
            animation = Live(pipe, Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.State)).State!);
        }
        return PrintAnimation(animation);
    }
}
