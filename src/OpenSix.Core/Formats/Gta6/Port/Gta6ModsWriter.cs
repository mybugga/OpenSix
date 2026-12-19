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
        long size = new FileInfo(full).Length;
        if (Path.GetPathRoot(mods.Root) is { } drive && new DriveInfo(drive).AvailableFreeSpace < size + (256L << 20))
            throw new IOException($"{relative} is {size / (double)(1L << 30):N1} GB and the drive of the \"mods\" folder has no room for a copy of it.");
        return mods.CopyToMods(relative, progress);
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
