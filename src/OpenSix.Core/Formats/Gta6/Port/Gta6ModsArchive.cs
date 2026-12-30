using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The game's archives and texture databases as mods change them. None is copied: the mod loader gives the game its own file
/// with the changes in it (<see cref="Rpf9Overlay"/>, <see cref="Gta6LooseFile"/>), which takes one that is new enough. A
/// file that really is in the mods folder is a Legacy copy, as OpenSix made them before 0.10: the game reads that one, and
/// changes go into it.
/// </summary>
public static class Gta6ModsArchive
{
    /// <summary>The version of the mod loader that reads a mods folder, null for none; replaced by tests, whose mods folders have none.</summary>
    internal static Func<string, Version?> LoaderOf { get; set; } = ModsFolder.RecordedLoader;

    /// <summary>
    /// Gets one of the game's archives ready to be changed and gives the path that stands for it in the mods folder. Installs
    /// ask <see cref="Need"/> first, for all they change, and <see cref="Gta6ModsLayout.Prepare"/>, which has more to tell.
    /// </summary>
    public static string Ready(string gameFolder, string modsFolder, string name, Rpf9Keys keys)
    {
        string path = Path.Combine(modsFolder, name);
        if (!Rpf9Overlay.Exists(path))
        {
            Need(modsFolder, name);
            Gta6GameUpdate.LetGo(gameFolder, modsFolder, keys, name);
        }
        else if (Rpf9Overlay.IsOutdated(path))
            Gta6GameUpdate.LetGo(modsFolder);
        return Rpf9Overlay.Begin(modsFolder, name, Path.Combine(gameFolder, name), keys);
    }

    /// <summary>The same for a texture database, which has to be the game's own with textures added or replaced.</summary>
    public static string ReadyTextures(string gameFolder, string modsFolder, string relative)
    {
        string source = Path.Combine(gameFolder, relative), path = Path.Combine(modsFolder, relative);
        Gta6TextureEdits.Renew(gameFolder, modsFolder, relative, []);
        if (!Gta6LooseFile.Exists(path))
        {
            Need(modsFolder, relative);
            Gta6LooseFile.Begin(modsFolder, relative, source);
        }
        else if (Gta6TexturePack.BlocksAdded(source, path) is not { } added || (added == 0 && Gta6LooseFile.LengthOf(path) != Gta6ModsRoom.LengthOf(source)))
            throw new InvalidOperationException($"{path} is not the game's {relative} with textures added or replaced: it is from another version of the game.");
        return path;
    }

    /// <summary>The path of a texture database as mods change it; the game's own when they don't.</summary>
    public static string TexturesPath(string gameFolder, string modsFolder, string relative) =>
        Path.Combine(modsFolder, relative) is var path && Gta6LooseFile.Exists(path) && !Gta6LooseFile.IsOutdated(path) ? path : Path.Combine(gameFolder, relative);

    /// <summary>What to say when the mod loader can't give the game changes of these files; null when it can, or has Legacy copies of all.</summary>
    public static string? Problem(string modsFolder, params IEnumerable<string> names) => Missing(modsFolder, NeededFor(modsFolder, names))?.Message;

    /// <summary>Refuses with <see cref="Problem"/>: to be called for all an install changes, before it writes anything.</summary>
    public static void Need(string modsFolder, params IEnumerable<string> names)
    {
        if (Missing(modsFolder, NeededFor(modsFolder, names)) is { } problem)
            throw problem;
    }

    /// <summary>The oldest mod loader that gives the game changes of these files; null when there are Legacy copies of all, which any can.</summary>
    internal static Version? NeededFor(string modsFolder, IEnumerable<string> names) =>
        names.All(name => File.Exists(Path.Combine(modsFolder, name))) ? null : ModsFolder.NeededLoader;

    /// <summary>What is wrong with a mods folder's mod loader when it has to be this one or a newer; null when it is.</summary>
    internal static Gta6LoaderException? Missing(string modsFolder, Version? needed)
    {
        var installed = LoaderOf(modsFolder);
        return needed == null || installed >= needed ? null : new Gta6LoaderException(needed, installed);
    }

    /// <summary>The path of one of the game's files in the game folder, given that path, that of its place in the mods folder or a full one.</summary>
    public static string NameOf(string gameFolder, string path)
    {
        var mods = new ModsFolder(gameFolder) { LoadedByRunner = true };
        string full = Path.GetFullPath(path, mods.GameRoot);
        return mods.IsInMods(full) ? Path.GetRelativePath(mods.Root, full) : mods.IsInGame(full) ? Path.GetRelativePath(mods.GameRoot, full)
            : throw new ArgumentException($"{full} is not in the game folder {mods.GameRoot}.");
    }

    /// <summary>What the mods in the mods folder that a path lies in change, to open archives as the game loads them; null for a path outside one.</summary>
    public static Rpf9Changes? ChangesFor(string path) => Rpf9Manifest.ModsFolderOf(path) is { } mods ? Rpf9Manifest.Changes(mods) : null;

    /// <summary>
    /// Opens an archive as the game loads it, with what mods and the user changed: one of the game's own, or the Legacy copy of
    /// one. The game's own archive beside a Legacy copy, which the game loads instead, is opened as it is.
    /// </summary>
    public static Rpf9Archive Open(string path, Rpf9Keys keys, Rpf9Names? names = null)
    {
        string loaded = LoadedPath(path);
        var changes = ChangesFor(loaded);
        if (changes == null && TwinOf(path) is { } twin && !File.Exists(Path.Combine(twin.Mods, twin.Name)))
            changes = Gta6ModsEdits.InGame(twin.Mods, twin.Name);
        return Rpf9Archive.Open(loaded, keys, names, changes);
    }

    /// <summary>The path that stands for one of the game's archives or texture databases together with the changes of it, when it has some; else the path itself.</summary>
    public static string LoadedPath(string path) => TwinOf(path) is { } twin && Path.Combine(twin.Mods, twin.Name) is var changed
        && (Rpf9Overlay.IsDirect(changed) || (Gta6LooseFile.IsDirect(changed) && !Gta6LooseFile.IsOutdated(changed))) ? changed : path;

    // The mods folder of the game that a file outside of it is one of, and what the file is called there.
    static (string Mods, string Name)? TwinOf(string path) => Rpf9Manifest.ModsFolderOf(path) == null && FindGameRoot(path) is { } game
        ? (Path.Combine(game, ModsFolder.FolderName), Path.GetRelativePath(game, Path.GetFullPath(path))) : null;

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
}

/// <summary>The mod loader is missing or too old for a change: nothing was changed, and it works once that is put right.</summary>
/// <param name="installed">The one there is; null for none.</param>
/// <param name="says">What to say, when that is something of its own.</param>
public sealed class Gta6LoaderException(Version needed, Version? installed, string? says = null) : InvalidOperationException(says ?? (needed > ModsFolder.LoaderVersion
    ? $"This needs OpenSix's mod loader {needed}, which comes with a newer OpenSix: this one has {ModsFolder.LoaderVersion}. Update OpenSix first."
    : installed == null ? $"This needs OpenSix's mod loader {needed}, and none is installed for this game. Install it first."
    : $"This needs OpenSix's mod loader {needed}; yours is {installed}. Update it first."))
{
    public Version Needed => needed;
    public Version? Installed => installed;

    /// <summary>The one this OpenSix comes with won't do either.</summary>
    public bool NeedsNewerOpenSix => needed > ModsFolder.LoaderVersion;
}
