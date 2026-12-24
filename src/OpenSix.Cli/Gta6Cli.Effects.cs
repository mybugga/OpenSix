using System.Globalization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;

// The Particle Builder from the command line: makes and changes particle projects (.o6fx), or the effect in an open
// Particle Builder window, where its user sees each change. Answers are JSON, for scripts and AIs.
static partial class Gta6Cli
{
    const string EffectsUsage = """
        Particle Builder: <fx> is a particle project (.o6fx), or "live" for the open Particle Builder window. Changes to a
        live effect show in the window at once, as steps its user can undo. Answers are JSON.
        opensix gta6 effect-help                          how to make an effect with these, with the edits' JSON and examples
        opensix gta6 effect-windows                       the open Particle Builder windows
        opensix gta6 effect-new <file.o6fx> <dictionary> <effect> [--name <name>] [--label <text>] [--author <name>] [--game <game>]
                                                          start one from one of the game's effects (particle-list has them)
        opensix gta6 effect-show <fx> [--game <game>]     its settings, layers and what is changed on each
        opensix gta6 effect-set <fx> [--layer <layer>] [--on yes|no] [--colour <RRGGBB|own>] [--size 1.5] [--speed 1.5]
                                [--amount 2] [--life 2] [--rise <m/s2>] [--tilt <degrees>] [--turn <degrees>] [--reset]
                                [--name <name>] [--label <text>] [--author <name>] [--game <game>]
                                                          change the whole effect, or one layer of it on top of that
        opensix gta6 effect-start <fx> <dictionary> <effect> [--game <game>]
                                                          start over from another of the game's effects
        opensix gta6 effect-apply <fx> <edits.json|-> [--game <game>]
                                                          make a list of edits, all or none (- reads them from the input)
        opensix gta6 effect-view <fx> <out.png> [--times <0.1,0.5,1>] [--size 320] [--game <game>]
                                                          draw roughly how it looks at some seconds; the game looks different
        opensix gta6 effect-build <fx> [--out <name.o6mod|name.zpt>] [--install] [--game <game>] [--mods <game>\mods]
                                                          make the effect, and install it (restart the game to load it;
                                                          particle-uninstall takes it out)
        Only for an open window ("live", or the file it has open):
        opensix gta6 effect-undo <fx>                     also effect-redo
        opensix gta6 effect-save <fx> [--out <file.o6fx>]
        opensix gta6 effect-wait <fx> --since <revision> [--timeout 60]
                                                          wait until the effect has changed after that revision (every
                                                          answer gives the present one), such as by the user
        """;

    const string EffectsGuide = """
        Making a particle effect for GTA VI with opensix
        ================================================
        Work with the user: they open OpenSix > Tools > Particle Builder, and you use "live" as the effect. They see every
        change as you make it, can change it too, and can undo what you did. Without a window, use a file: effect-new makes one.

        A loop that works:
          1. opensix gta6 particle-list smoke                 the game's effects: "<dictionary> <effect>"
          2. opensix gta6 effect-start live <dictionary> <effect>
          3. opensix gta6 effect-show live                    layers, what is changed, the revision
          4. opensix gta6 effect-set live --layer spike --colour 40A0FF --size 2
          5. opensix gta6 effect-view live look.png           then look at the picture
          6. opensix gta6 effect-wait live --since 12         wait for the user's own changes, then read them ("changedBy")
        Ask the user before effect-build --install: it changes their mods folder.

        An effect is made of layers (such as dust, debris and sparks). Name one by the end of its name, or by a part no other
        has. Settings without --layer are for all of them, and a layer's own come on top: size 2 for the effect and 1.5 for a
        layer make that layer 3 times as large.
        size, speed, amount and life are times the original's, 0.01 to 100. rise is what pulls the particles up more than
        before in m/s2 (negative: down). tilt leans the way they go forward, and turn turns it to the right, in degrees; what
        goes all round can't be turned. "colour" is RRGGBB, or "own" for the game's. A layer that is "on": false makes nothing.
        "notes" in the answers say what can't be changed on this effect.

        The picture is only a rough preview: soft round particles, with none of the game's textures, light, wind or models. The
        game looks different. "setByTheGame" names what the game itself has to set while the effect plays (such as a pressure);
        an effect with those may look different when it is played from the console. "showsByItself": false makes nothing there
        at all until the game sets one of them: start from another effect.

        Edits for effect-apply (one undo step, all or none):
          [
            {"dictionary":"scr_css_fmm","effect":"scr_css_fmm_fist_impact"},
            {"name":"my_smash","label":"Smash","size":2.5,"amount":3},
            {"layer":"impact_dust","colour":"C8B090","life":1.5,"rise":0.5},
            {"layer":"spike","on":false},
            {"layer":"impact_debris","reset":true,"speed":1.4,"tilt":45}
          ]
        """;

    // An effect to work on: the project in a file, or in an open window (then the file may be null).
    sealed record OpenEffect(Gta6ParticleProject Project, string? File, string? Pipe, Gta6ParticleState? State);

    static OpenEffect FindEffect(string target)
    {
        var windows = Gta6ParticleLive.Windows();
        if (target.Equals("live", StringComparison.OrdinalIgnoreCase))
            return windows.Count switch
            {
                1 => Live(windows[0].Pipe, windows[0].State),
                0 => throw new InvalidOperationException("No Particle Builder window is open. Open it in OpenSix under Tools > Particle Builder, or name a project file."),
                _ => throw new InvalidOperationException("Several Particle Builder windows are open: name the file of the one you mean (effect-windows lists them), or have the user close the others."),
            };
        string file = Path.GetFullPath(target);
        // A file that a window has open is changed there: its user would overwrite a change of the file.
        foreach (var (pipe, state) in windows)
            if (state.File != null && Path.GetFullPath(state.File).Equals(file, StringComparison.OrdinalIgnoreCase))
                return Live(pipe, state);
        return new OpenEffect(Gta6ParticleProject.Load(File.ReadAllText(file)), file, null, null);
    }

    static OpenEffect Live(string pipe, Gta6ParticleState state) => new(Gta6ParticleProject.Load(state.Project), state.File, pipe, state);

    static int AskEffectWindow(string target, Gta6ParticleRequest request, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string pipe = FindEffect(target).Pipe ?? throw new InvalidOperationException($"No Particle Builder window has {target} open; this command is for an open one.");
        return PrintEffect(Live(pipe, Gta6ParticleLive.Ask(pipe, request)), EffectSource(options, keys));
    }

    static int EditEffect(string target, IReadOnlyList<Gta6ParticleEdit> edits, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var effect = FindEffect(target);
        var source = EffectSource(options, keys);
        if (effect.Pipe != null)
            return PrintEffect(Live(effect.Pipe, Gta6ParticleLive.Ask(effect.Pipe, new Gta6ParticleRequest(Gta6ParticleCommand.Edit) { Edits = edits })), source);
        var edited = Gta6ParticleEdit.ApplyAll(effect.Project, edits, source);
        File.WriteAllText(effect.File!, edited.Save());
        return PrintEffect(effect with { Project = edited }, source);
    }

    static Func<string, Gta6ParticleEffects> EffectSource(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var loaded = new Dictionary<string, Gta6ParticleEffects>(StringComparer.OrdinalIgnoreCase);
        return dictionary =>
        {
            if (loaded.TryGetValue(dictionary, out var effects))
                return effects;
            var (data, flags) = Gta6ParticleInstaller.Extract(Folders(options).Game, keys, dictionary);
            return loaded[dictionary] = Gta6ParticleEffects.Load(data, flags);
        };
    }

    static int NewEffect(string file, string dictionary, string effect, Dictionary<string, string> options, Rpf9Keys keys)
    {
        if (File.Exists(file))
            throw new InvalidOperationException($"{file} exists already: effect-set changes it.");
        var source = EffectSource(options, keys);
        var project = EffectSettings(options).Apply(new Gta6ParticleProject { Dictionary = dictionary, Effect = effect }, source);
        File.WriteAllText(file, project.Save());
        return PrintEffect(new OpenEffect(project, Path.GetFullPath(file), null, null), source);
    }

    static Gta6ParticleEdit EffectSettings(Dictionary<string, string> options) => new()
    {
        Name = options.GetValueOrDefault("name"),
        Label = options.GetValueOrDefault("label"),
        Author = options.GetValueOrDefault("author"),
        Layer = options.GetValueOrDefault("layer"),
        Reset = options.ContainsKey("reset") ? true : null,
        On = options.GetValueOrDefault("on") switch { null => null, "yes" => true, "no" => false, _ => throw new ArgumentException("--on is yes or no.") },
        Colour = options.GetValueOrDefault("colour"),
        Size = CliOptions.FloatOrNull(options, "size"),
        Speed = CliOptions.FloatOrNull(options, "speed"),
        Amount = CliOptions.FloatOrNull(options, "amount"),
        Life = CliOptions.FloatOrNull(options, "life"),
        Rise = CliOptions.FloatOrNull(options, "rise"),
        Tilt = CliOptions.FloatOrNull(options, "tilt"),
        Turn = CliOptions.FloatOrNull(options, "turn"),
    };

    // ------------------------------------------------------------------ answers

    static int PrintEffect(OpenEffect effect, Func<string, Gta6ParticleEffects> source)
    {
        var project = effect.Project;
        var dictionary = source(project.Dictionary);
        var rule = Gta6ParticleEdit.FindEffect(dictionary, project.Effect);
        var parts = Gta6ParticleAddon.Parts(dictionary, project.Effect, project.Changes);
        return PrintJson(new
        {
            project.Name,
            project.Label,
            project.Author,
            From = new { project.Dictionary, project.Effect },
            effect.File,
            Live = effect.State is not { } state ? null : new { state.Revision, state.ChangedBy, state.Unsaved, state.Layer },
            Whole = Adjustment(project.Changes),
            Layers = Gta6ParticleAddon.Layers(rule).Select(layer => new { layer.Name, Changes = Adjustment(project.Adjustment(layer.Name)) }),
            SingleProperties = project.Changes.Keys.Count,
            rule.Loops,
            rule.SetByTheGame,
            ShowsByItself = Gta6ParticlePreview.ShowsAnything(dictionary, rule),
            NotInPreview = Gta6ParticlePreview.NotShown(parts),
            Notes = parts.NoEffect,
        });
    }

    static object Adjustment(Gta6ParticleAdjustment made) => new
    {
        On = !made.Off,
        Colour = made.Colour is { } colour ? Gta6ParticleProject.ColourText(colour) : Gta6ParticleEdit.OwnColour,
        made.Size, made.Speed, made.Amount, made.Life, made.Rise, made.Tilt, made.Turn,
    };

    static int PrintEffectWindows() => PrintJson(Gta6ParticleLive.Windows().Select(window => new
    {
        Gta6ParticleProject.Load(window.State.Project).Name,
        window.State.File,
        window.State.Unsaved,
        window.State.Revision,
    }));

    static int ViewEffect(string target, string output, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var project = FindEffect(target).Project;
        var parts = Gta6ParticleAddon.Parts(EffectSource(options, keys)(project.Dictionary), project.Effect, project.Changes);
        float length = new Gta6ParticlePreview(parts).Length;
        var times = options.GetValueOrDefault("times")?.Split(',').Select(time => float.Parse(time, CultureInfo.InvariantCulture)).ToArray()
            ?? [.. new[] { 0.05f, 0.15f, 0.3f, 0.5f, 0.8f }.Select(part => MathF.Round(part * length, 2))];
        File.WriteAllBytes(output, Gta6ParticlePreview.Picture(parts, times, CliOptions.Int(options, "size", 320)));
        return PrintJson(new
        {
            Picture = Path.GetFullPath(output), Columns = times.Select(time => string.Create(CultureInfo.InvariantCulture, $"{time} s")), Seconds = MathF.Round(length, 2),
            Scale = "a floor line each metre (each ten when seen from far); the grey post is as tall as a person",
            Note = "Approximate preview. The game will look different.", NotInPreview = Gta6ParticlePreview.NotShown(parts),
        });
    }

    static int BuildEffect(string target, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string? output = options.GetValueOrDefault("out");
        bool install = options.ContainsKey("install");
        if (output == null && !install)
            throw new InvalidOperationException("Give --out <name.o6mod> to write a package to share, --install to add the effect to the mods folder, or both.");
        var project = FindEffect(target).Project;
        var (game, mods) = Folders(options);
        Gta6ParticleInstaller.RequireNewName(game, keys, project.Name);
        var (data, flags) = Gta6ParticleInstaller.Extract(game, keys, project.Dictionary);
        var built = project.Build(data, flags);
        var log = new List<string>(built.Log);
        string label = project.Label ?? project.Name;
        if (output != null && Path.GetExtension(output).Equals(Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase))
            Gta6ParticleAddon.WritePackage(output, built, label, project.Author ?? "Unknown");
        else if (output != null)
            File.WriteAllBytes(output, built.Data);
        if (install)
        {
            Gta6VehicleInstaller.ModsCopy(game, mods, "data.rpf", log);
            log.AddRange(Gta6ParticleInstaller.Install(mods, keys, built, label));
        }
        return PrintJson(new
        {
            project.Name, File = output == null ? null : Path.GetFullPath(output), Installed = install, Log = log,
            Next = install ? $"Restart the game, then type in the in-game console: particle {project.Name} {project.Name}" : null,
        });
    }

    static int WaitForEffect(string target, Dictionary<string, string> options, Rpf9Keys keys)
    {
        const int Interval = 300;
        int since = CliOptions.Int(options, "since", 0);
        var end = DateTime.UtcNow.AddSeconds(CliOptions.Float(options, "timeout", 60));
        var effect = FindEffect(target);
        string pipe = effect.Pipe ?? throw new InvalidOperationException($"No Particle Builder window has {target} open.");
        while (effect.State!.Revision <= since && DateTime.UtcNow < end)
        {
            Thread.Sleep(Interval);
            effect = Live(pipe, Gta6ParticleLive.Ask(pipe, new Gta6ParticleRequest(Gta6ParticleCommand.State)));
        }
        return PrintEffect(effect, EffectSource(options, keys));
    }
}
