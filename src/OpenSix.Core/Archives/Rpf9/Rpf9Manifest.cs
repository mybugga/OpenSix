using System.Globalization;
using System.Text;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>Where an owner's file goes in the load order: the plugin reads the files by name, and a later line wins.</summary>
public enum Rpf9ManifestLayer
{
    /// <summary>
    /// Changes that count as the archives' own (<see cref="Rpf9Archive.Open(string, Rpf9Keys, Rpf9Names?, Rpf9Changes?)"/>), so
    /// that installers build on them: what was changed inside a Legacy copy before it was converted, and imported peds.
    /// </summary>
    Base = 0,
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
/// <param name="Archives">The archives without a copy that its data lies in, as the mods folder names them. The plugin leaves the
/// whole file out when the game has another version of one of them than the file was written for.</param>
public sealed record Rpf9ManifestFile(string Path, string Owner, IReadOnlyList<Rpf9ManifestSection> Sections, IReadOnlyList<string> Archives)
{
    internal const string ByHand = "file:";

    public IEnumerable<string> Lines => Sections.SelectMany(section => section.Lines);

    /// <summary>Whether it names no owner, as one that no tool wrote.</summary>
    public bool IsByHand => Owner.StartsWith(ByHand, StringComparison.Ordinal);

    /// <summary>Whether its mod is installed, but changes nothing (<see cref="Rpf9Manifest.Empty"/>).</summary>
    public bool IsEmptied => Sections.Count == 0 && !IsByHand;

    /// <summary>Whether an archive is one of <see cref="Archives"/>: what the file has for that never lies in a copy.</summary>
    internal bool Names(string archive) => Archives.Contains(archive, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The redirects and additions the larp plugin applies (<see cref="Rpf9Redirect"/>, <see cref="Rpf9Addition"/>), one file
/// per owner (a tool, a pack, a vehicle) in <c>mods\opensix\redirects</c>, so a tool only ever rewrites its own lines. A
/// file is <c>&lt;layer&gt;-&lt;owner&gt;.txt</c>: its first line names the owner (<c># owner &lt;owner&gt;</c>), then come its
/// <c># pack &lt;group&gt;</c> sections. The plugin reads every file in name order (plugins/larp/larp_mods.cpp), so the
/// layer prefix decides which line wins when two name the same entry: the user's own edits load last. Files written by hand
/// (without an owner line) are read but never changed. For archives without a copy, lines after a heading say where the data
/// lies (<see cref="Rpf9Overlay.LinesFor"/>); they are the plugin's alone, and made anew with each writing.
/// </summary>
public static class Rpf9Manifest
{
    public const string Folder = @"opensix\redirects";
    const string OwnerPrefix = "# owner ", PackPrefix = "# pack ", DataHeading = "# where the data above lies", ArchivePrefix = "archive ", DataPrefix = "data ";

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
        string[] all = [.. File.ReadAllLines(path).Select(line => line.Trim())];
        foreach (string line in all.TakeWhile(line => line != DataHeading))
        {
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
        return new(path, owner.Length > 0 ? owner : Rpf9ManifestFile.ByHand + Path.GetFileName(path), sections,
            [.. all.SkipWhile(line => line != DataHeading).Skip(1).TakeWhile(line => line.StartsWith(ArchivePrefix, StringComparison.Ordinal)).Select(line => line.Split(' ')[1].Replace('/', '\\'))]);
    }

    /// <summary>The file of an owner, if it has one.</summary>
    public static Rpf9ManifestFile? Find(string modsFolder, string owner) => Read(modsFolder).FirstOrDefault(file => file.Owner == owner);

    /// <summary>
    /// The archives that have a copy now and had none when mods' data was added to them, or when files were written that name
    /// them. The plugin leaves those files out once the copy isn't the same as the game's own any more.
    /// </summary>
    internal static IReadOnlyList<string> PutOver(string modsFolder, IReadOnlyList<Rpf9ManifestFile>? files = null) =>
        [.. Rpf9Overlay.PutOver(modsFolder).Where(archive => archive.HasData || (files ??= Read(modsFolder)).Any(file => file.Names(archive.Name))).Select(archive => archive.Name)];

    /// <summary>The archives that the file of an owner names (<see cref="Rpf9ManifestFile.Archives"/>).</summary>
    internal static IReadOnlyList<string> ArchivesOf(string modsFolder, Rpf9ManifestLayer layer, string owner) =>
        Path.Combine(FolderOf(modsFolder), FileName(layer, owner)) is var path && File.Exists(path) ? ReadFile(path).Archives : [];

    /// <summary>The owners whose name starts with <paramref name="prefix"/>.</summary>
    public static IReadOnlyList<string> Owners(string modsFolder, string prefix) =>
        [.. Read(modsFolder).Select(file => file.Owner).Where(owner => owner.StartsWith(prefix, StringComparison.Ordinal))];

    /// <summary>The mods folder a path lies in, if it has lists.</summary>
    internal static string? ModsFolderOf(string path)
    {
        string? mods = Path.GetDirectoryName(Path.GetFullPath(path));
        while (mods != null && !Directory.Exists(FolderOf(mods)))
            mods = Path.GetDirectoryName(mods);
        return mods;
    }

    /// <summary>The changes that count as the own contents of an archive in a mods folder (<see cref="Rpf9ManifestLayer.Base"/>); null when there are none.</summary>
    internal static Rpf9Changes? OwnChanges(string archivePath)
    {
        var files = ModsFolderOf(archivePath) is not { } mods ? []
            : Taken(mods, [.. Directory.EnumerateFiles(FolderOf(mods), $"{(int)Rpf9ManifestLayer.Base:00}-*.txt").Order(StringComparer.OrdinalIgnoreCase).Select(ReadFile)]);
        return files.Count == 0 ? null : Rpf9Changes.Of(files);
    }

    /// <summary>What the files have the game read in place of archives' entries.</summary>
    internal static Rpf9Changes Changes(string modsFolder) => Rpf9Changes.Of(Taken(modsFolder, Read(modsFolder)));

    // The files that the plugin takes: one for another version of an archive is left out with all that it changes in others too.
    // (A copy that was put over an archive counts as one: nobody here reads it together with what mods have outside of it.)
    static IReadOnlyList<Rpf9ManifestFile> Taken(string modsFolder, IReadOnlyList<Rpf9ManifestFile> files)
    {
        string[] left = files.All(file => file.Archives.Count == 0) ? [] : [.. Rpf9Overlay.Outdated(modsFolder), .. PutOver(modsFolder, files)];
        return left.Length == 0 ? files : [.. files.Where(file => !left.Any(file.Names))];
    }

    /// <summary>Every redirect and add line of every file.</summary>
    public static IEnumerable<string> AllLines(string modsFolder) => Read(modsFolder).SelectMany(file => file.Lines);

    /// <summary>
    /// Writes an owner's file anew with these sections (an owner with no lines has no file). Written beside the file first and
    /// moved over it, so the plugin never sees half a file.
    /// </summary>
    public static void Write(string modsFolder, Rpf9ManifestLayer layer, string owner, IEnumerable<Rpf9ManifestSection> sections) =>
        Write(modsFolder, layer, owner, sections, Read(modsFolder));

    /// <summary>
    /// The same with every manifest file read already (<paramref name="files"/>): for many owners at once, each of which
    /// would read them all again.
    /// </summary>
    internal static void Write(string modsFolder, Rpf9ManifestLayer layer, string owner, IEnumerable<Rpf9ManifestSection> sections,
        IReadOnlyList<Rpf9ManifestFile> files)
    {
        var kept = sections.Where(section => section.Lines.Count > 0).ToList();
        string path = Path.Combine(FolderOf(modsFolder), FileName(layer, owner));
        foreach (var other in files.Where(file => file.Owner == owner && !string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)))
            File.Delete(other.Path);
        if (kept.Count == 0)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        // (What it has in an archive that a copy was put over since isn't in that copy.)
        var named = files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase))?.Archives;
        var text = TextOf(owner, kept, Rpf9Overlay.LinesFor(modsFolder, kept.SelectMany(section => section.Lines), Rpf9Overlay.Direct(modsFolder, named)));
        WholeFile.Write(path, temporary => File.WriteAllLines(temporary, text));
    }

    /// <summary>An owner's file, with the lines that say where its data lies.</summary>
    internal static IEnumerable<string> TextOf(string owner, IEnumerable<Rpf9ManifestSection> sections, IReadOnlyList<string> data) =>
    [
        OwnerPrefix + owner,
        "# Written by OpenSix: change it with the tool that installed it, not by hand.",
        .. sections.SelectMany(section => section.Lines.Prepend(PackPrefix + section.Group)),
        .. data.Count > 0 ? data.Prepend(DataHeading) : [],
    ];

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

    /// <summary>Takes every line out of an owner's file, whose mod stays installed by it but changes nothing until it is written again.</summary>
    /// <param name="why">What to say of that in the file.</param>
    internal static void Empty(Rpf9ManifestFile file, string why) =>
        WholeFile.Write(file.Path, temporary => File.WriteAllLines(temporary, [OwnerPrefix + file.Owner, "# " + why]));

    /// <summary>Takes an owner's file away.</summary>
    public static void Remove(string modsFolder, string owner) => Remove(modsFolder, new HashSet<string> { owner });

    /// <summary>Takes these owners' files away.</summary>
    public static void Remove(string modsFolder, IReadOnlySet<string> owners)
    {
        foreach (var file in Read(modsFolder).Where(file => owners.Contains(file.Owner)))
            File.Delete(file.Path);
    }

    /// <summary>
    /// Changes lines of owners' files in place (sections and order kept), for when another tool moved those owners' data
    /// within an archive: for each owner, its old lines and what they are now.
    /// </summary>
    public static void ReplaceLines(string modsFolder, IReadOnlyDictionary<string, Dictionary<string, string>> replacements)
    {
        if (replacements.Count == 0)
            return;
        var files = Read(modsFolder);
        foreach (var (owner, lines) in replacements)
            if (files.FirstOrDefault(file => file.Owner == owner) is { } file)
                Write(modsFolder, LayerOf(file.Path), owner, file.Sections.Select(section =>
                    new Rpf9ManifestSection(section.Group, [.. section.Lines.Select(line => lines.GetValueOrDefault(line, line))])), files);
    }

    /// <summary>Writes the files anew whose data (<see cref="Rpf9Overlay"/>) moved to other files.</summary>
    public static void RefreshData(string modsFolder)
    {
        var direct = Rpf9Overlay.Direct(modsFolder);
        foreach (var file in Read(modsFolder).Where(file => !file.IsByHand))
        {
            string[] before = File.ReadAllLines(file.Path);
            if (!before.Any(line => line.StartsWith(DataPrefix, StringComparison.Ordinal)))
                continue;
            string[] now = [.. TextOf(file.Owner, file.Sections, Rpf9Overlay.LinesFor(modsFolder, file.Lines, direct))];
            if (!now.SequenceEqual(before))
                WholeFile.Write(file.Path, temporary => File.WriteAllLines(temporary, now));
        }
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
