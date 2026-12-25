using System.Text;
using System.Text.RegularExpressions;

namespace OpenSix.Core.Tests;

/// <summary>opensix.exe's options: each command knows its own, and refuses others before it does anything.</summary>
public sealed partial class CommandLineTests
{
    static readonly string Cli = Path.Combine(Repository.Folder, "src", "OpenSix.Cli");

    // Where a member of a class starts, and its name.
    [GeneratedRegex(@"^    (?:(?:public|internal|private) )?(?:const|static) .*?(?:\b(?<name>[A-Z]\w*)(?:<\w+>)?\(|\b(?<name>[A-Z]\w*) =)", RegexOptions.Multiline)]
    private static partial Regex Member();

    [GeneratedRegex(@"options\??\.(?:GetValueOrDefault|ContainsKey|TryGetValue)\(\s*""(?<name>[a-z0-9-]+)""|options\[""(?<name>[a-z0-9-]+)""\]|CliOptions\.\w+\(options, ""(?<name>[a-z0-9-]+)""")]
    private static partial Regex Read();

    static IReadOnlySet<string> ReadIn(string code) => Read().Matches(code).Select(m => m.Groups["name"].Value).ToHashSet();

    // A class's members by name, over all its files.
    static ILookup<string, string> Members(params string[] files) => files.SelectMany(file =>
    {
        string code = File.ReadAllText(Path.Combine(Cli, file)).ReplaceLineEndings("\n");
        var starts = Member().Matches(code);
        return starts.Select((m, i) => (Name: m.Groups["name"].Value, Code: code[m.Index..(i + 1 < starts.Count ? starts[i + 1].Index : code.Length)]));
    }).ToLookup(m => m.Name, m => m.Code);

    // The options read by a piece of code and by every member of its class it leads to.
    static SortedSet<string> Reached(string code, ILookup<string, string> members)
    {
        var options = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>();
        var open = new Queue<string>([code]);
        while (open.TryDequeue(out string? piece))
        {
            options.UnionWith(ReadIn(piece));
            foreach (string name in Regex.Matches(piece, @"(?<![\w.""])[A-Z]\w*").Select(m => m.Value).Where(name => members.Contains(name) && seen.Add(name)))
                foreach (string body in members[name])
                    open.Enqueue(body);
        }
        return options;
    }

    // The cases of the switch in Run, at its indentation, each with its command words and its code.
    static IEnumerable<(string Command, string Code)> Cases(string run, int indentation)
    {
        var starts = Regex.Matches(run, $@"^ {{{indentation}}}case (?<labels>""[^\n]*?)(?: when |:)|^ {{{indentation}}}default:", RegexOptions.Multiline);
        for (int i = 0; i < starts.Count; i++)
            foreach (Match label in Regex.Matches(starts[i].Groups["labels"].Value, "\"([^\"]+)\""))
                yield return (label.Groups[1].Value, run[starts[i].Index..(i + 1 < starts.Count ? starts[i + 1].Index : run.Length)]);
    }

    static SortedDictionary<string, SortedSet<string>> OptionsInTheCode()
    {
        var found = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void Add(string command, IEnumerable<string> options)
        {
            if (!found.TryGetValue(command, out var set))
                found[command] = set = new(StringComparer.Ordinal);
            set.UnionWith(options);
        }
        var main = Members("Program.cs");
        foreach (var (command, code) in Cases(main["Run"].Single(), 16))
            Add(command, Reached(code, main));
        var gta6 = Members([.. Directory.GetFiles(Cli, "Gta6Cli*.cs").Select(Path.GetFileName)!]);
        foreach (var (command, code) in Cases(gta6["Run"].Single(), 12))
            Add("gta6 " + command, Reached(code, gta6));
        var rpf8 = Members("Rpf8Cli.cs");
        Add("rpf8", Reached(rpf8["Run"].Single(), rpf8));
        Add("yldb", Reached(rpf8["RunYldb"].Single(), rpf8));
        return found;
    }

    [Fact]
    public void EveryCommandKnowsTheOptionsItReads()
    {
        var found = OptionsInTheCode();
        Assert.True(found.Count > 90, $"only {found.Count} commands found");
        var text = new StringBuilder();
        foreach (var (command, options) in found)
            text.Append($"        [\"{command}\"] = \"{string.Join(' ', options)}\",\n");
        string file = Path.Combine(Cli, "CommandLine.Options.cs"), code = File.ReadAllText(file).ReplaceLineEndings("\n");
        int start = code.IndexOf("    {\n", code.IndexOf("Options = new()", StringComparison.Ordinal), StringComparison.Ordinal) + 6, end = code.IndexOf("    };", start, StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("OPENSIX_WRITE_CLI_OPTIONS") == "1")
            File.WriteAllText(file, code[..start] + text + code[end..]);
        else
            Assert.Equal(text.ToString(), code[start..end]);
    }

    // No option is read in a place the search above doesn't reach.
    [Fact]
    public void NoOptionInTheCodeIsMissed()
    {
        var all = Directory.GetFiles(Cli, "*.cs").SelectMany(file => ReadIn(File.ReadAllText(file))).ToHashSet();
        var reached = OptionsInTheCode().Values.SelectMany(options => options).ToHashSet();
        Assert.Equal(["help"], all.Except(reached).Where(option => option != "keys").Order());
        // Every read is of a form the search knows.
        foreach (string file in Directory.GetFiles(Cli, "*.cs").Where(file => !Path.GetFileName(file).StartsWith("CommandLine", StringComparison.Ordinal) && !file.EndsWith("CliOptions.cs")))
            foreach (string line in File.ReadLines(file).Where(line => Regex.IsMatch(line, @"\boptions(\.|\[)") && !line.Contains("opensix ")))
                Assert.True(Read().IsMatch(line), $"{Path.GetFileName(file)}: {line.Trim()}");
    }

    static string? Problem(string line)
    {
        var (words, options) = CommandLine.Parse([.. Regex.Matches(line, "\"([^\"]*)\"|(\\S+)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)]);
        return CommandLine.Problem(words, options.Keys);
    }

    [Theory]
    [InlineData("gta6 port-auto a.rar --dyr", "no option --dyr. Did you mean --dry?")]
    [InlineData("gta6 port-auto --dyr a.rar", "no option --dyr. Did you mean --dry?")]
    [InlineData("gta6 object-port a.rar --Movable", "Did you mean --movable?")]
    [InlineData("gta6 object-list --unknown x", "It takes --blender, --game, --help, --keys, --mods.")]
    [InlineData("gta6 object-port a.rar --name", "--name needs a value")]
    [InlineData("ls a.rpf --limit 3", "no option --limit")]
    [InlineData("gta6 object-port a.rar --install --game x --mods y --keys z", null)]
    [InlineData("gta6 vehicle-port a.rar --dry", null)]
    [InlineData("gta6 object-list --dry", "no option --dry-run")]
    [InlineData("gta6 weapon-port a.rar b.rar --install yes --donor WEAPON_X", null)]
    [InlineData("gta6 anim-pose a.o6anim fist 20 --bone R_Hand --who ped2", null)]
    [InlineData("gta6 anim-hold a.o6anim L_Hand --on car --hand grip", null)]
    [InlineData("gta6 anim-carry a.o6anim ball --on ped1 --hand", "--hand needs a value")]
    [InlineData("gta6 anim-key a.o6anim R_Finger21 20 --hand grip", "no option --hand")]
    [InlineData("gta6 not-a-command --what x", null)]
    [InlineData("find a.rpf x --limit 3", null)]
    // Two commands' options that were called the same once, one with a value and one without.
    [InlineData("gta6 anim-props --with-parts", null)]
    [InlineData("gta6 kit-albedo-test a b c --parts body=0", null)]
    [InlineData("gta6 kit-albedo-test a b c --parts", "--parts needs a value")]
    public void OptionsACommandDoesntHaveAreRefused(string line, string? problem)
    {
        if (problem == null)
            Assert.Null(Problem(line));
        else
            Assert.Contains(problem, Problem(line));
    }

    // The porters install by themselves; "--install no", from when they had to be told to, still doesn't.
    [Theory]
    [InlineData("gta6 vehicle-port a.rar --install no", true)]
    [InlineData("gta6 port-auto --install false a.rar", true)]
    [InlineData("gta6 weapon-port a.rar --pack-only", true)]
    [InlineData("gta6 object-port a.rar --install", false)]
    [InlineData("gta6 clothing-port a.rar", false)]
    [InlineData("gta6 import-anim a.fbx --install no", false)]
    public void InstallNoOnlyMakesThePack(string line, bool packOnly) =>
        Assert.Equal(packOnly, CommandLine.Parse(line.Split(' ')).Options.ContainsKey("pack-only"));

    // Every line of the guide and of the tool's own help that starts with opensix, with the options it names.
    [Fact]
    public void EveryCommandInTheGuideIsTaken()
    {
        var lines = Directory.GetFiles(Path.Combine(Repository.Folder, "docs", "user-guide"), "*.md").SelectMany(File.ReadLines)
            .SelectMany(line => Regex.Matches(line, @"(?:^|`)(?:\.\\)?opensix(?:\.exe)? (?<command>[^`#]+)").Select(m => m.Groups["command"].Value.Trim())).ToList();
        Assert.True(lines.Count > 30, $"only {lines.Count} commands found");
        foreach (string line in lines)
            Assert.True(Problem(line) == null, $"{line}: {Problem(line)}");
        foreach (string file in Directory.GetFiles(Cli, "*.cs"))
            foreach (Match usage in Regex.Matches(File.ReadAllText(file).ReplaceLineEndings("\n"), @"^        opensix (?<command>(?:gta6 )?[a-z0-9-]+)(?<rest>[^\n]*(?:\n {20,45}\[[^\n]*)*)", RegexOptions.Multiline))
                foreach (Match option in Regex.Matches(usage.Groups["rest"].Value, @"(?<=[\[| ])--(?<name>[a-z][a-z0-9-]*)"))
                    Assert.True(CommandLine.Problem(usage.Groups["command"].Value.Split(' '), [option.Groups["name"].Value]) is null or "", $"{usage.Groups["command"].Value} --{option.Groups["name"].Value}");
    }
}
