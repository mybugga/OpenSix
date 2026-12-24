using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Changes to GTA VI files made in their copies in the "mods" folder, as the app's Edit mode makes them, for tools without
/// a UI: a file of the game folder is copied to <c>&lt;game&gt;\mods</c> first (the game's own stay as they are), then an
/// archive entry is written in place when its new contents fit its place, or appended and redirected at run time by
/// OpenSix's runner plugin (<see cref="Gta6ModsEdits"/>) when they don't.
/// </summary>
public static class Gta6ModsWriter
{
    /// <summary>The GTA VI game folder a path lies in (the folder holding <c>packs.rpf</c>, above a "mods" folder if any); null when none.</summary>
    public static string? FindGameRoot(string path)
    {
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!); folder != null; folder = folder.Parent)
        {
            if (folder.Name.Equals(ModsFolder.FolderName, StringComparison.OrdinalIgnoreCase) && folder.Parent is { } game && IsGameRoot(game.FullName))
                return game.FullName;
            if (IsGameRoot(folder.FullName))
                return folder.FullName;
        }
        return null;
    }

    static bool IsGameRoot(string folder) => File.Exists(Path.Combine(folder, "packs.rpf"));

    /// <summary>
    /// The copy in the "mods" folder of a file of the game folder (made when there is none yet; a big archive takes a while),
    /// or the file itself when it already is in the "mods" folder.
    /// </summary>
    public static string ModsCopy(string path, string gameRoot, IProgress<double>? progress = null)
    {
        var mods = new ModsFolder(gameRoot) { LoadedByRunner = true };
        string full = Path.GetFullPath(path);
        if (mods.IsInMods(full))
            return full;
        if (!mods.IsInGame(full))
            throw new ArgumentException($"{full} is not in the game folder {mods.GameRoot}.");
        string relative = full[(mods.GameRoot.Length + 1)..];
        string twin = Path.Combine(mods.Root, relative);
        if (File.Exists(twin))
            return twin;
        NeedRoom(mods.GameRoot, mods.Root, relative);
        return mods.CopyToMods(relative, progress);
    }

    /// <summary>Told of each copy of a game archive before it is made, which takes minutes. Without a listener the log names it afterwards.</summary>
    public static event Action<string>? Copying;

    /// <summary>Says that a game archive is about to be copied.</summary>
    internal static void Announce(string gameFolder, string name, List<string>? log = null)
    {
        string line = $"Copying {name} ({Size(LengthOf(Path.Combine(gameFolder, name)))}) into the mods folder (once; the game's own stays as it is)...";
        if (Copying is { } told)
            told(line);
        else
            log?.Add(line);
    }

    /// <summary>Those of the game's archives that the mods folder has no copy of yet, with their sizes.</summary>
    public static IReadOnlyList<(string Name, long Length)> Missing(string gameFolder, string modsFolder, params IEnumerable<string> names) =>
        [.. names.Distinct(StringComparer.OrdinalIgnoreCase).Where(name => !File.Exists(Path.Combine(modsFolder, name))).Select(name => (name, LengthOf(Path.Combine(gameFolder, name))))];

    /// <summary>
    /// Refuses when the mods folder's drive has no room for the copies of those of <paramref name="names"/> that are still to
    /// be made: to be called for all an install needs, before it writes anything.
    /// </summary>
    public static void NeedRoom(string gameFolder, string modsFolder, params IEnumerable<string> names) =>
        NeedRoom(modsFolder, new Gta6SpaceNeed(Missing(gameFolder, modsFolder, names)));

    /// <summary>Refuses when the mods folder's drive has no room for what an install needs, before it writes anything.</summary>
    public static void NeedRoom(string modsFolder, Gta6SpaceNeed need)
    {
        if (NoRoom(modsFolder, need) is { } problem)
            throw new IOException(problem + " Nothing was copied.");
    }

    /// <summary>What an install that needs copies of <paramref name="names"/> has to copy first, and whether there is room, in a sentence.</summary>
    public static string Plan(string gameFolder, string modsFolder, params IEnumerable<string> names) =>
        Plan(modsFolder, new Gta6SpaceNeed(Missing(gameFolder, modsFolder, names)));

    /// <summary>
    /// What an install has to copy first, and whether there is room for all it needs, in a sentence. The copies by name are on
    /// a second line.
    /// </summary>
    public static string Plan(string modsFolder, Gta6SpaceNeed need) => NoRoom(modsFolder, need)
        ?? (need.Copies.Count == 0 ? "Installing it copies none of the game's archives: the mods folder has them."
            : $"Installing it first copies {Size(need.Copies.Sum(copy => copy.Length))} of the game's archives into the mods folder{Free(modsFolder)}.\nCopied: {Listed(need.Copies)}.");

    static string Free(string modsFolder) => DriveOf(modsFolder) is { } drive ? $" ({Size(FreeSpace(modsFolder))} free on drive {drive})" : "";

    // Null for a folder that is on no drive of its own letter.
    static char? DriveOf(string modsFolder) => Path.GetPathRoot(Path.GetFullPath(modsFolder)) is [var drive, ':', ..] ? drive : null;

    /// <summary>What to say when the mods folder's drive has no room for what an install needs; null when it has.</summary>
    internal static string? NoRoom(string modsFolder, Gta6SpaceNeed need)
    {
        if (need is { Copies.Count: 0, Working: 0 } || DriveOf(modsFolder) is not { } drive)
            return null;
        // What a copy that was broken off left behind is written over.
        return NoRoom(need, FreeSpace(modsFolder)
            + need.Copies.Select(copy => new FileInfo(Path.Combine(modsFolder, copy.Name + CopySuffix))).Where(file => file.Exists).Sum(file => file.Length), drive);
    }

    /// <summary>The free space of the drive a mods folder is on; replaced by tests.</summary>
    internal static Func<string, long> FreeSpace { get; set; } = modsFolder => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(modsFolder))!).AvailableFreeSpace;

    static string Listed(IReadOnlyList<(string Name, long Length)> copies) => string.Join(", ", copies.Select(copy =>
        $"{(copy.Name.EndsWith(Gta6AddonParts.BeforeAddonsSuffix, StringComparison.Ordinal) ? "a backup of " + Path.GetFileNameWithoutExtension(copy.Name) : copy.Name)} ({Size(copy.Length)})"));

    internal const string CopySuffix = ".opensix-copy";

    internal static string? NoRoom(Gta6SpaceNeed need, long free, char drive)
    {
        long needed = need.Copies.Sum(copy => copy.Length) + need.Working + (256L << 20);
        return needed <= free ? null
            : $"Not enough free space on drive {drive}: {Size(needed)} needed, {Size(free)} free." +
              (need.Copies.Count == 0 ? "" : $" The mods folder needs copies of {Listed(need.Copies)}, and some room to work in.");
    }

    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB" : $"{Math.Max(1, bytes >> 20):N0} MB";

    // Also of a file that is a link, whose own length is 0.
    internal static long LengthOf(string file)
    {
        using var handle = File.OpenHandle(file, share: FileShare.ReadWrite);
        return RandomAccess.GetLength(handle);
    }

    /// <summary>
    /// Writes new contents for an entry of an archive copy in the "mods" folder: in place when they fit the entry's place
    /// (the table stays as the game signed it), else appended and redirected, of any size. An entry redirected once stays
    /// redirected. Gives whether it was written in place, and a note to show when there is one.
    /// </summary>
    public static (bool InPlace, string? Note) Write(string modsRoot, string archivePath, IReadOnlyList<int> location, Rpf9Replacement replacement, Rpf9Keys keys)
    {
        if (Gta6ModsEdits.Find(modsRoot, archivePath, location) == null)
        {
            try
            {
                Rpf9Archive.EditInPlace(archivePath, keys, [new Rpf9EntryEdit(location, replacement)]);
                return (true, null);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
            {
            }
        }
        var (_, note) = Gta6ModsEdits.Replace(modsRoot, archivePath, location, replacement.ReadAll(), keys, replacement.ResourceFlags, replacement.ResourceKind);
        return (false, note);
    }

    /// <summary>
    /// Page flags for a resource whose new contents are <paramref name="length"/> bytes: the system (first) section takes
    /// the change and the graphics section keeps its size, as when an edit adds structures or names. Throws when the length
    /// can't be split so.
    /// </summary>
    public static ulong GrownFlags(ulong flags, long length)
    {
        long system = (long)(flags & 0xFFFFFFF0), graphics = (long)(flags >> 32 & 0xFFFFFFF0), grown = length - graphics;
        if (length % 16 != 0 || grown <= 0 || grown > 0xFFFFFFF0)
            throw new InvalidDataException($"A resource of {length:N0} bytes can't keep its {graphics:N0}-byte graphics section (it had {system + graphics:N0} bytes).");
        return (flags & 0xFFFFFFFF0000000FUL) | (ulong)grown;
    }
}

/// <summary>The room an install needs on the mods folder's drive: for the copies it makes, which stay, and to work in.</summary>
/// <param name="Copies">The copies still to be made, by their path in the mods folder.</param>
/// <param name="Working">Bytes for files that are only there while it works, and for what it adds.</param>
public sealed record Gta6SpaceNeed(IReadOnlyList<(string Name, long Length)> Copies, long Working = 0);
