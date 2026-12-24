using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;

// Particle effects from the command line: finds the game's, and makes addon ones from them.
static partial class Gta6Cli
{
    const string ParticlesUsage = """
        opensix gta6 particle-list [<text>] [--game <game>]
                                                          the game's particle effects, "<dictionary> <effect>" (those with
                                                          the text in their name)
        opensix gta6 particle-show <dictionary> [--game <game>]
                                                          what a dictionary's effects are made of: rules, properties, keys
        opensix gta6 particle-make <dictionary> <effect> --name <name> [--effect <name>] [--colour <RRGGBB>] [--size 1.5]
                                [--speed 1.5] [--amount 2] [--life 2] [--edits <edits.json>]
                                [--out <name.o6mod|name.zpt>] [--author <name>]
                                [--install] [--label <text>] [--game <game>] [--mods <game>\mods]
                                                          an effect of your own from one of the game's: a dictionary <name>
                                                          with the effect under the same name (or --effect), in another
                                                          colour, with larger, faster, more or longer lasting particles
                                                          (times the original's). --edits sets single properties:
                                                          [{"rule":"<rule>","property":"ptxu_Size:m_whdMaxKFP",
                                                            "keys":[[0,0.1,0.1],[1,2,2]]}] (a time from 0 to 1, then up to
                                                          four values). --out writes a mod package anyone can
                                                          install (.o6mod), or the dictionary alone. --install adds it to the mods folder, in place of
                                                          an older one of that name; restart the game to load it, and
                                                          play it with particle <name> <name> in the in-game console.
        opensix gta6 particle-installed [--mods <game>\mods]
                                                          the addon effects in the mods folder
        opensix gta6 particle-uninstall <dictionary> [--mods <game>\mods]
                                                          take one out again (close the game first)
        opensix gta6 particle-names [--game <game>] [--mods <game>\mods]
                                                          have the in-game console know the game's effects by name
        """;

    static readonly JsonSerializerOptions EditsJson = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static int ListParticles(string text, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var effects = Gta6ParticleInstaller.ReadAll(Folders(options).Game, keys)
            .SelectMany(dictionary => dictionary.EffectRules.Select(effect => $"{dictionary.Name} {effect.Name}"))
            .Where(line => line.Contains(text, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToList();
        PrintLog(effects);
        Console.Error.WriteLine($"{effects.Count:N0} effects.");
        return 0;
    }

    static int ShowParticles(string dictionary, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (data, flags) = Gta6ParticleInstaller.Extract(Folders(options).Game, keys, dictionary);
        Console.Write(Gta6ParticleEffects.Load(data, flags).Describe());
        return 0;
    }

    static int MakeParticles(string dictionary, string effect, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string name = options["name"], effectName = options.GetValueOrDefault("effect") ?? name;
        string? output = options.GetValueOrDefault("out");
        bool install = options.ContainsKey("install");
        if (!install && output == null)
            throw new InvalidOperationException("Give --out <name.o6mod> to write a package to share, --install to add the effect to the mods folder, or both.");
        var changes = new Gta6ParticleChanges
        {
            Colour = options.GetValueOrDefault("colour") is { } colour ? Gta6ParticleProject.ParseColour(colour) : null,
            Size = CliOptions.Float(options, "size", 1),
            Speed = CliOptions.Float(options, "speed", 1),
            Amount = CliOptions.Float(options, "amount", 1),
            Life = CliOptions.Float(options, "life", 1),
            Keys = options.GetValueOrDefault("edits") is { } edits ? Edits(edits) : [],
        };
        var (game, mods) = Folders(options);
        Gta6ParticleInstaller.RequireNewName(game, keys, name);
        var (data, flags) = Gta6ParticleInstaller.Extract(game, keys, dictionary);
        var built = Gta6ParticleAddon.Build(data, flags, effect, name, effectName, changes);
        PrintLog(built.Log);
        string label = options.GetValueOrDefault("label") ?? name;
        if (output != null && Path.GetExtension(output).Equals(Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase))
        {
            Gta6ParticleAddon.WritePackage(output, built, label, options.GetValueOrDefault("author") ?? "Unknown");
            Console.WriteLine($"Wrote {output}: open it with OpenSix, or install it with opensix gta6 package-install.");
        }
        else if (output != null)
        {
            File.WriteAllBytes(output, built.Data);
            Console.WriteLine($"Wrote {output} ({built.Data.Length:N0} bytes, page flags {built.Flags:X16}).");
        }
        if (install)
        {
            var copying = new List<string>();
            Gta6VehicleInstaller.ModsCopy(game, mods, "data.rpf", copying);
            PrintLog([.. copying, .. Gta6ParticleInstaller.Install(mods, keys, built, label)]);
            Console.WriteLine($"Restart the game to load it, then type in the in-game console: particle {name} {effectName}");
        }
        return 0;
    }

    static int ListInstalledParticles(Dictionary<string, string> options)
    {
        var effects = Gta6ParticleInstaller.List(Folders(options).Mods);
        PrintLog([.. effects.Select(effect => $"{effect.Dictionary} {effect.Effect}  \"{effect.Label}\"")]);
        Console.Error.WriteLine($"{effects.Count:N0} addon effects.");
        return 0;
    }

    static int NameParticles(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        Gta6ParticleInstaller.WriteConsoleNames(mods, Gta6ParticleInstaller.ReadAll(game, keys));
        Console.WriteLine("The in-game console knows the game's particle effects from its next start: particle list <text>.");
        return 0;
    }

    static IReadOnlyList<Gta6ParticleKeyEdit> Edits(string file)
    {
        try
        {
            var edits = JsonSerializer.Deserialize<List<Gta6ParticleKeyEdit>>(File.ReadAllText(file), EditsJson) ?? [];
            return edits.All(edit => edit is { Rule: not null, Property: not null, Keys: not null } && edit.Keys.All(key => key != null)) ? edits
                : throw new ArgumentException($"{file}: each edit needs \"rule\", \"property\" and \"keys\".");
        }
        catch (JsonException error)
        {
            throw new ArgumentException($"{file}: {error.Message}");
        }
    }
}
