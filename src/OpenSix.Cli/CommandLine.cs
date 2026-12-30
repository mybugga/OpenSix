/// <summary>
/// A command line taken apart: its words, and its options with their values. An option its command doesn't have is refused
/// before the command runs: it used to be ignored, so that a misspelt --dry installed after all.
/// </summary>
static partial class CommandLine
{
    // Options without a value.
    static readonly HashSet<string> Flags = ["deep", "ytd", "adjacent", "protect-mesh", "dry-run", "female", "install", "in-place",
        "keep-rest-frames", "footsteps", "stiff", "movable", "colours", "yes", "keep-skin", "donor-masks", "no-donor-masks", "pack-only", "reset", "keep",
        "thrown", "falls", "cycle", "walking", "with-parts", "back", "delete-old", "update", "update-loader", "help"];

    // Taken by every command of a group, whether it needs them or not.
    static readonly string[] Everywhere = ["keys", "help"], Gta6Everywhere = [.. Everywhere, "game", "mods", "blender"];

    public static (List<string> Words, Dictionary<string, string> Options) Parse(string[] args)
    {
        var words = new List<string>();
        var options = new Dictionary<string, string>();
        bool installs = true;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i].StartsWith("--", StringComparison.Ordinal) ? args[i][2..] : "";
            if (name == "dry")
                name = "dry-run";
            if (Flags.Contains(name))
            {
                // A flag may be followed by yes/no (--install yes), which older docs and scripts pass.
                string? answer = i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : null;
                if (answer is "yes" or "true" or "no" or "false")
                    i++;
                if (answer is "no" or "false")
                {
                    options.Remove(name);
                    installs &= name != "install";
                }
                else
                    options[name] = "true";
            }
            else if (name.Length > 0 && i + 1 < args.Length)
                options[name] = args[++i];
            else
                words.Add(args[i]);
        }
        // What the porters did before they installed by themselves.
        if (!installs && Own(words).Contains("pack-only"))
            options["pack-only"] = "true";
        return (words, options);
    }

    /// <summary>What is wrong with the options, or null. A command that isn't known has its usage printed instead.</summary>
    public static string? Problem(IReadOnlyList<string> words, IEnumerable<string> options)
    {
        string command = Command(words);
        if (!Options.ContainsKey(command))
            return null;
        string[] known = [.. Own(words), .. words[0] == "gta6" ? Gta6Everywhere : Everywhere];
        if (known.Contains("dry-run"))
            known = [.. known, "dry"];
        // An option at the end with no value after it is left among the words.
        string? last = words.FirstOrDefault(word => word.StartsWith("--", StringComparison.Ordinal))?[2..];
        if ((last == null ? options : options.Append(last)).FirstOrDefault(option => !known.Contains(option)) is { } unknown)
            return $"opensix {command} has no option --{unknown}. " + (Closest(unknown, known) is { } closest ? $"Did you mean --{closest}?"
                : $"It takes {string.Join(", ", known.Distinct().Order(StringComparer.Ordinal).Select(option => "--" + option))}.");
        return last == null ? null : $"--{last} needs a value after it.";
    }

    static string Command(IReadOnlyList<string> words) => words.Count > 1 && words[0] == "gta6" ? $"gta6 {words[1]}" : words.FirstOrDefault() ?? "";

    static string[] Own(IReadOnlyList<string> words) => Options.GetValueOrDefault(Command(words), "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static string? Closest(string text, IEnumerable<string> known)
    {
        var (distance, best) = known.Select(option => (Distance: Distance(text.ToLowerInvariant(), option), Option: option)).MinBy(candidate => candidate.Distance);
        return distance < text.Length && distance <= Math.Max(2, text.Length / 3) ? best : null;
    }

    // The letters to add, drop or change to make one word of the other.
    static int Distance(string a, string b)
    {
        int[] row = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int before = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
                (before, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, before + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
