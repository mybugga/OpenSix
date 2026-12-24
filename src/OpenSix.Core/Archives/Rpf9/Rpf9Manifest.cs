using System.Globalization;
using System.Text;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>Where an owner's file goes in the load order: the plugin reads the files by name, and a later line wins.</summary>
public enum Rpf9ManifestLayer
{
    Peds = 10,
    Vehicles = 20,
    Weapons = 25,
    /// <summary>The item database, which weapons and vehicles share.</summary>
    Items = 27,
    Animations = 30,
    AssetAddons = 40,
    /// <summary>After the asset addons, whose edits of the shared audio modules the weapons' are made on.</summary>
    WeaponSounds = 45,
    Packages = 50,
    Dev = 60,
    Edits = 80,
    User = 90,
}

/// <summary>A <c># pack &lt;group&gt;</c> section of a manifest file and its lines.</summary>
public sealed record Rpf9ManifestSection(string Group, IReadOnlyList<string> Lines);

/// <summary>One owner's manifest file.</summary>
public sealed record Rpf9ManifestFile(string Path, string Owner, IReadOnlyList<Rpf9ManifestSection> Sections)
{
    public IEnumerable<string> Lines => Sections.SelectMany(section => section.Lines);
}

/// <summary>
/// The redirects and additions the larp plugin applies (<see cref="Rpf9Redirect"/>, <see cref="Rpf9Addition"/>), one file
/// per owner (a tool, a pack, a vehicle) in <c>mods\opensix\redirects</c>, so a tool only ever rewrites its own lines. A
/// file is <c>&lt;layer&gt;-&lt;owner&gt;.txt</c>: its first line names the owner (<c># owner &lt;owner&gt;</c>), then come its
/// <c># pack &lt;group&gt;</c> sections. The plugin reads every file in name order (plugins/larp/larp_mods.cpp), so the
/// layer prefix decides which line wins when two name the same entry: the user's own edits load last. Files written by hand
/// (without an owner line) are read but never changed.
/// </summary>
public static class Rpf9Manifest
{
    public const string Folder = @"opensix\redirects";
    const string OwnerPrefix = "# owner ", PackPrefix = "# pack ";

    public static string FolderOf(string modsFolder) => Path.Combine(modsFolder, Folder);

    /// <summary>
    /// The file name for an owner: the layer, then the owner lower-cased with <c>:</c> as <c>~</c> and spaces as <c>+</c>.
    /// Other characters become <c>_</c>, and such a name (or one cut at 80 characters) gets a hash of the owner, so two owners
    /// never share a file.
    /// </summary>
    public static string FileName(Rpf9ManifestLayer layer, string owner)
    {
        var slug = new StringBuilder();
        bool lossy = false;
        foreach (char c in owner)
        {
            char lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-')
                slug.Append(lower);
            else if (c == ':')
                slug.Append('~');
            else if (c == ' ')
                slug.Append('+');
            else
            {
                slug.Append('_');
                lossy = true;
            }
            lossy |= lower != c;
        }
        if (slug.Length > 80)
        {
            slug.Length = 80;
            lossy = true;
        }
        string name = slug.ToString().TrimEnd('.');
        if (lossy)
            name += string.Create(CultureInfo.InvariantCulture, $"-h{Fnv1a(owner):x8}");
        return string.Create(CultureInfo.InvariantCulture, $"{(int)layer:00}-{name}.txt");
    }

    /// <summary>Every manifest file, in the order the plugin loads them.</summary>
    public static IReadOnlyList<Rpf9ManifestFile> Read(string modsFolder)
    {
        string folder = FolderOf(modsFolder);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.txt")
            .Where(path => Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(path).StartsWith('.'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(ReadFile)];
    }

    static Rpf9ManifestFile ReadFile(string path)
    {
        string owner = "";
        var sections = new List<Rpf9ManifestSection>();
        string group = "";
        var lines = new List<string>();
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.StartsWith(OwnerPrefix, StringComparison.Ordinal) && owner.Length == 0 && sections.Count == 0 && lines.Count == 0)
                owner = line[OwnerPrefix.Length..];
            else if (line.StartsWith(PackPrefix, StringComparison.Ordinal))
            {
                if (lines.Count > 0)
                    sections.Add(new(group, lines));
                (group, lines) = (line[PackPrefix.Length..], []);
            }
            else if (line.StartsWith("redirect ", StringComparison.Ordinal) || line.StartsWith("add ", StringComparison.Ordinal))
                lines.Add(line);
        }
        if (lines.Count > 0)
            sections.Add(new(group, lines));
        return new(path, owner.Length > 0 ? owner : "file:" + Path.GetFileName(path), sections);
    }

    /// <summary>The file of an owner, if it has one.</summary>
    public static Rpf9ManifestFile? Find(string modsFolder, string owner) => Read(modsFolder).FirstOrDefault(file => file.Owner == owner);

    /// <summary>The owners whose name starts with <paramref name="prefix"/>.</summary>
    public static IReadOnlyList<string> Owners(string modsFolder, string prefix) =>
        [.. Read(modsFolder).Select(file => file.Owner).Where(owner => owner.StartsWith(prefix, StringComparison.Ordinal))];

    /// <summary>Every redirect and add line of every file.</summary>
    public static IEnumerable<string> AllLines(string modsFolder) => Read(modsFolder).SelectMany(file => file.Lines);

    /// <summary>
    /// Writes an owner's file anew with these sections (an owner with no lines has no file). Written beside the file first and
    /// moved over it, so the plugin never sees half a file.
    /// </summary>
    public static void Write(string modsFolder, Rpf9ManifestLayer layer, string owner, IEnumerable<Rpf9ManifestSection> sections)
    {
        var kept = sections.Where(section => section.Lines.Count > 0).ToList();
        string path = Path.Combine(FolderOf(modsFolder), FileName(layer, owner));
        foreach (var other in Read(modsFolder).Where(file => file.Owner == owner && !string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)))
            File.Delete(other.Path);
        if (kept.Count == 0)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        Directory.CreateDirectory(FolderOf(modsFolder));
        var text = new List<string> { OwnerPrefix + owner, "# Written by OpenSix: change it with the tool that installed it, not by hand." };
        foreach (var section in kept)
        {
            text.Add(PackPrefix + section.Group);
            text.AddRange(section.Lines);
        }
        string temporary = path + ".tmp";
        File.WriteAllLines(temporary, text);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Writes an owner's file with one section, named after the owner.</summary>
    public static void Write(string modsFolder, Rpf9ManifestLayer layer, string owner, IEnumerable<Rpf9Redirect> redirects,
        IEnumerable<Rpf9Addition>? additions = null) =>
        Write(modsFolder, layer, owner, [new Rpf9ManifestSection(owner,
            [.. redirects.Select(redirect => redirect.ToLine()), .. (additions ?? []).Select(addition => addition.ToLine())])]);

    /// <summary>
    /// Adds redirects to an owner's file, replacing its earlier ones for the same entries (the developer commands, which keep
    /// no state to rebuild from).
    /// </summary>
    public static void Merge(string modsFolder, Rpf9ManifestLayer layer, string owner, IEnumerable<Rpf9Redirect> redirects)
    {
        var added = redirects.Select(redirect => redirect.ToLine()).ToList();
        var keys = added.Select(EntryKey).ToHashSet();
        var earlier = Find(modsFolder, owner)?.Lines.Where(line => !keys.Contains(EntryKey(line))) ?? [];
        Write(modsFolder, layer, owner, [new Rpf9ManifestSection(owner, [.. earlier, .. added])]);
    }

    /// <summary>Takes an owner's file away.</summary>
    public static void Remove(string modsFolder, string owner)
    {
        foreach (var file in Read(modsFolder).Where(file => file.Owner == owner))
            File.Delete(file.Path);
    }

    /// <summary>
    /// Changes lines of an owner's file in place (sections and order kept), for when another tool moved that owner's data
    /// within an archive.
    /// </summary>
    public static void ReplaceLines(string modsFolder, string owner, IReadOnlyDictionary<string, string> replacements)
    {
        if (Find(modsFolder, owner) is not { } file)
            return;
        var layer = LayerOf(file.Path);
        Write(modsFolder, layer, owner, file.Sections.Select(section =>
            new Rpf9ManifestSection(section.Group, [.. section.Lines.Select(line => replacements.GetValueOrDefault(line, line))])));
    }

    /// <summary>The layer a file is in, from its name.</summary>
    public static Rpf9ManifestLayer LayerOf(string path) =>
        int.TryParse(Path.GetFileName(path).Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int layer) && Enum.IsDefined((Rpf9ManifestLayer)layer)
            ? (Rpf9ManifestLayer)layer
            : Rpf9ManifestLayer.User;

    /// <summary>
    /// Entries named by lines of more than one owner (the later file's line wins in the game), as "archive id/record at"
    /// with the owners.
    /// </summary>
    public static IReadOnlyList<(string Entry, IReadOnlyList<string> Owners)> Conflicts(string modsFolder) =>
        [.. Read(modsFolder).SelectMany(file => file.Lines.Where(line => line.StartsWith("redirect ", StringComparison.Ordinal))
                .Select(line => (Entry: EntryKey(line), file.Owner)))
            .GroupBy(x => x.Entry)
            .Select(group => (group.Key, (IReadOnlyList<string>)[.. group.Select(x => x.Owner).Distinct()]))
            .Where(conflict => conflict.Item2.Count > 1)];

    // "redirect <archive id> <record at>": the entry a redirect line names.
    internal static string EntryKey(string line) => string.Join(' ', line.Split(' ').Take(3));

    static uint Fnv1a(string text)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
            hash = (hash ^ b) * 16777619;
        return hash;
    }
}
