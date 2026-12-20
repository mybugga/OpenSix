using System.Text.Json;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// Names for the hashes in meta files: structure, member and enum names (case-sensitive hash) and the names behind
/// hash values (lower-case hash). OpenSix ships no names; they are learned from the user's game files, from the
/// strings stored in a file, from names typed in XML, and optionally from a catalogue file the user provides.
/// </summary>
public sealed class MetaNames
{
    readonly Dictionary<uint, string> caseSensitive = [];
    readonly Dictionary<uint, string> lowerCase = [];
    readonly Dictionary<uint, List<string>> flagOrder = [];

    public int Count => caseSensitive.Count;

    /// <summary>Spelling candidates for names stored as lower-case RAGE hashes.</summary>
    public IReadOnlyCollection<string> KnownHashNames => lowerCase.Values;

    /// <summary>Default location of the learned names: %LOCALAPPDATA%\OpenSix\Meta\names.txt.</summary>
    public static string DefaultDirectory =>
        Path.Combine(AppDataFolder.Path, "Meta");

    public void Add(string name)
    {
        // Older learned lists hold bytes of binary files read as text; XML can't carry those characters.
        if (string.IsNullOrEmpty(name) || name.Any(char.IsControl))
            return;
        caseSensitive.TryAdd(GtaHash.JoaatCaseSensitive(name), name);
        // Hash values prefer the all-lower-case spelling (the game's file names use it).
        uint lower = GtaHash.Joaat(name);
        if (!lowerCase.TryGetValue(lower, out var existing) || (existing.Any(char.IsUpper) && !name.Any(char.IsUpper)))
            lowerCase[lower] = name;
        // Type names are shown with "__" where the game writes "::"; both spellings hash to the shown name.
        if (name.Contains("__"))
            caseSensitive.TryAdd(GtaHash.JoaatCaseSensitive(name.Replace("__", "::")), name);
    }

    public void AddRange(IEnumerable<string> names)
    {
        foreach (var name in names)
            Add(name);
    }

    /// <summary>A structure, member or enum identifier name.</summary>
    public string? Identifier(uint hash) => caseSensitive.GetValueOrDefault(hash);

    /// <summary>The name behind a hash value (lower-case hashing), or null.</summary>
    public string? HashValue(uint hash) => lowerCase.GetValueOrDefault(hash);

    /// <summary>The order in which a flag enum's identifiers are printed, when a catalogue provides it.</summary>
    public IReadOnlyList<string>? FlagOrder(uint enumHash) => flagOrder.GetValueOrDefault(enumHash);

    /// <summary>Loads a plain name list (one name per line); missing files are ignored.</summary>
    public void LoadList(string path)
    {
        if (File.Exists(path))
            LoadLines(File.ReadLines(path));
    }

    void LoadLines(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var name = line.Trim();
            if (name.StartsWith('#'))
                continue;
            int slash = name.LastIndexOf('\\');
            Add(slash >= 0 ? name[(slash + 1)..] : name);
        }
    }

    /// <summary>The names of common meta types, members and enum values that ship with OpenSix.</summary>
    public void LoadWellKnown()
    {
        using var stream = typeof(MetaNames).Assembly.GetManifestResourceStream("OpenSix.WellKnownNames.txt");
        if (stream == null)
            return;
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
            lines.Add(line);
        LoadLines(lines);
    }

    /// <summary>
    /// Loads names from a catalogue file (JSON: classes with members, enums with values and flag order) if present.
    /// The catalogue is optional user-provided data; OpenSix works without it.
    /// </summary>
    public void LoadCatalogue(string path)
    {
        if (!File.Exists(path))
            return;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        if (document.RootElement.TryGetProperty("classes", out var classes))
        {
            foreach (var cls in classes.EnumerateObject())
            {
                Add(cls.Name);
                if (cls.Value.TryGetProperty("members", out var members))
                    foreach (var member in members.EnumerateArray())
                        if (member.TryGetProperty("name", out var name) && name.GetString() is { } n)
                            Add(n);
            }
        }
        if (document.RootElement.TryGetProperty("enums", out var enums))
        {
            foreach (var en in enums.EnumerateObject())
            {
                Add(en.Name);
                if (en.Value.TryGetProperty("values", out var values))
                    foreach (var value in values.EnumerateArray())
                        if (value.TryGetProperty("name", out var name) && name.GetString() is { } n)
                            Add(n);
                if (en.Value.TryGetProperty("flagsTextOrder", out var order) && order.ValueKind == JsonValueKind.Array)
                    flagOrder[GtaHash.JoaatCaseSensitive(en.Name)] = order.EnumerateArray().Select(o => o.GetString() ?? "").ToList();
            }
        }
    }

    /// <summary>Names from the default locations: the learned list, the user's list and an optional catalogue.</summary>
    public static MetaNames LoadDefault()
    {
        var names = new MetaNames();
        names.LoadWellKnown();
        try
        {
            names.LoadCatalogue(Path.Combine(DefaultDirectory, "catalogue.json"));
        }
        catch (JsonException error)
        {
            // The catalogue is optional: a damaged one costs its names, not the metadata viewer.
            System.Diagnostics.Trace.WriteLine($"catalogue.json was not read: {error.Message}");
        }
        names.LoadList(Path.Combine(DefaultDirectory, "names.txt"));
        names.LoadList(Path.Combine(DefaultDirectory, "user.txt"));
        return names;
    }
}
