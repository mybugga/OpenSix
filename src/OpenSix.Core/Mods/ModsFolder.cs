using System.Globalization;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Mods;

/// <summary>
/// GTA V's "mods" folder: whole top-level archives are copied to
/// <c>&lt;game&gt;\mods\&lt;same relative path&gt;</c>, and a game plugin makes the game prefer those copies.
/// </summary>
public sealed class ModsFolder(string gameRoot)
{
    public const string FolderName = "mods";
    public static string UpdateRpfRelativePath { get; } = Path.Combine("update", "update.rpf");

    /// <summary>Plugins that redirect archive loads to the mods folder: OpenIV's, and OpenSix's own.</summary>
    public static readonly string[] ModsPluginFiles = ["OpenIV.asi", "OpenSix.asi"];

    public string GameRoot { get; } = Path.GetFullPath(gameRoot).TrimEnd('\\');
    public string Root => Path.Combine(GameRoot, FolderName);

    public bool Exists => Directory.Exists(Root);

    /// <summary>
    /// The ASI loader that loads *.asi plugins into the game: dinput8.dll for GTA V Legacy (as OpenIV and Script Hook V
    /// install it), version.dll for GTA V Enhanced, which doesn't load dinput8.dll.
    /// </summary>
    public string AsiLoaderFile => IsEnhanced ? "version.dll" : "dinput8.dll";

    /// <summary>The game folder holds GTA V Enhanced (GTA5_Enhanced.exe) rather than Legacy.</summary>
    public bool IsEnhanced => File.Exists(Path.Combine(GameRoot, "GTA5_Enhanced.exe"));

    /// <summary>
    /// A mods plugin is present (OpenIV checks only for OpenIV.asi; OpenSix.asi counts too). For a game a runner starts
    /// (GTA VI), OpenSix's plugin beside the runner: <see cref="IsRunnerPluginInstalled"/>.
    /// </summary>
    public bool IsPluginInstalled => LoadedByRunner ? IsRunnerPluginInstalled : ModsPluginFiles.Any(f => File.Exists(Path.Combine(GameRoot, f)));

    /// <summary>
    /// The game is run by another program, and the plugin that makes it read the mods folder goes beside that program, not
    /// in the game folder: GTA VI, run on PC by larp, with OpenSix's <see cref="RunnerPluginFile"/> beside larp.exe. It
    /// opens <c>mods\&lt;path&gt;</c> in place of any file of the game's package that has a copy there, and applies the
    /// redirects and additions OpenSix writes (<c>mods\opensix-redirects.txt</c>).
    /// </summary>
    public bool LoadedByRunner { get; init; }

    /// <summary>OpenSix's plugin for larp: it stands in for the system's XInput DLL, which larp.exe loads from its own folder.</summary>
    public const string RunnerPluginFile = "xinput1_4.dll";

    /// <summary>Where the runner's program is (larp's <c>bin</c> folder, with larp.exe), when known.</summary>
    public string? RunnerFolder { get; set; }

    /// <summary>OpenSix's plugin is beside the runner (another program's <see cref="RunnerPluginFile"/> doesn't count).</summary>
    public bool IsRunnerPluginInstalled => RunnerFolder != null && IsOpenSixRunnerPlugin(Path.Combine(RunnerFolder, RunnerPluginFile));

    /// <summary>Whether a file is OpenSix's larp plugin: it names the manifest it reads (<c>opensix-redirects.txt</c>, UTF-16).</summary>
    public static bool IsOpenSixRunnerPlugin(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 << 20)
                return false;
            var marker = System.Text.Encoding.Unicode.GetBytes("opensix-redirects.txt");
            return File.ReadAllBytes(path).AsSpan().IndexOf(marker) >= 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Where OpenSix's runner plugin loads *.asi plugins from (<c>&lt;game&gt;\asi</c>), once the runner has mapped the game.
    /// Without this folder it loads none.
    /// </summary>
    public string RunnerAsiFolder => Path.Combine(GameRoot, "asi");

    /// <summary>
    /// Puts OpenSix's plugin (<paramref name="plugin"/>) beside the runner, and makes the mods folder and the
    /// <see cref="RunnerAsiFolder"/>. Another program's <see cref="RunnerPluginFile"/> there is kept as
    /// <c>xinput1_4.dll.opensix-backup</c> (once). Fails while the runner is running (the file is in use).
    /// </summary>
    public void InstallRunnerPlugin(string plugin)
    {
        if (RunnerFolder == null)
            throw new InvalidOperationException("The runner's folder is not known.");
        string target = Path.Combine(RunnerFolder, RunnerPluginFile);
        if (File.Exists(target) && !IsOpenSixRunnerPlugin(target))
        {
            string backup = target + ".opensix-backup";
            if (!File.Exists(backup))
                File.Copy(target, backup);
        }
        File.Copy(plugin, target, overwrite: true);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(RunnerAsiFolder);
    }

    /// <summary>The folder of a running larp.exe, if one runs: the runner, found without asking.</summary>
    public static string? FindRunningRunner()
    {
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("larp"))
        {
            try
            {
                if (process.MainModule?.FileName is { } exe)
                    return Path.GetDirectoryName(exe);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
        return null;
    }

    public bool IsAsiLoaderInstalled => File.Exists(Path.Combine(GameRoot, AsiLoaderFile));

    /// <summary>True for paths inside the game folder.</summary>
    public bool IsInGame(string path) => path.StartsWith(GameRoot + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for paths inside the mods folder.</summary>
    public bool IsInMods(string path) => path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Splits a location (an archive path that may continue into nested archives and folders) at the top-level
    /// archive on disk. Returns null if the location is not inside an archive in the game folder.
    /// </summary>
    public (string TopLevelRelative, string Inner)? SplitArchiveLocation(string location)
    {
        if (!IsInGame(location))
            return null;
        var relative = location[(GameRoot.Length + 1)..];
        var parts = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var built = "";
        for (int i = 0; i < parts.Length; i++)
        {
            built = i == 0 ? parts[0] : built + "\\" + parts[i];
            if (Rpf7Archive.IsArchiveName(parts[i]) && File.Exists(Path.Combine(GameRoot, built)))
                return (built, string.Join('\\', parts.Skip(i + 1)));
        }
        return null;
    }

    /// <summary>The mods-folder twin of a location in a game archive (same path below mods\).</summary>
    public string? TwinOf(string location)
    {
        if (IsInMods(location) || SplitArchiveLocation(location) is not { } split)
            return null;
        var twin = Path.Combine(Root, split.TopLevelRelative);
        return split.Inner.Length == 0 ? twin : twin + "\\" + split.Inner;
    }

    /// <summary>The top-level archive of a location already has a copy in the mods folder.</summary>
    public bool HasTwin(string location) =>
        SplitArchiveLocation(location) is { } split && File.Exists(Path.Combine(Root, split.TopLevelRelative));

    /// <summary>
    /// Copies a top-level game archive (relative to the game folder) into the mods folder. An existing copy is never
    /// overwritten. Returns the path of the copy.
    /// </summary>
    public string CopyToMods(string topLevelRelative, IProgress<double>? progress = null) =>
        CopyArchive(topLevelRelative, replaceExisting: false, progress);

    /// <summary>Stages the full update.rpf before replacing the mods copy.</summary>
    public string ReplaceUpdateRpf(IProgress<double>? progress = null) =>
        CopyArchive(UpdateRpfRelativePath, replaceExisting: true, progress);

    string CopyArchive(string topLevelRelative, bool replaceExisting, IProgress<double>? progress)
    {
        var source = Path.Combine(GameRoot, topLevelRelative);
        var target = Path.Combine(Root, topLevelRelative);
        if (!replaceExisting && File.Exists(target))
            return target;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + $".{Guid.NewGuid():N}.opensix-copy";
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[4 << 20];
                long length = Math.Max(1, input.Length);
                long done = 0;
                int count;
                while ((count = input.Read(buffer)) != 0)
                {
                    output.Write(buffer, 0, count);
                    done += count;
                    progress?.Report((double)done / length);
                }
            }

            try
            {
                File.Move(temp, target, replaceExisting);
            }
            catch (IOException) when (!replaceExisting && File.Exists(target))
            {
                // A concurrent ordinary copy already created the destination.
            }
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return target;
    }

    /// <summary>
    /// Editing a game archive outside the mods folder is blocked only when the user opted in to "edit only in mods",
    /// a mods plugin is installed (for a game a runner starts, GTA VI, whether or not it is), and the archive is in the
    /// game folder but not in mods.
    /// </summary>
    public bool IsEditAllowed(string archiveLocation, bool notifyOutsideMods, bool editOnlyInMods) =>
        !((LoadedByRunner || IsPluginInstalled) && notifyOutsideMods && editOnlyInMods && IsInGame(archiveLocation) && !IsInMods(archiveLocation));

    /// <summary>
    /// The mods copy of update.rpf is outdated when the [VERSION_NUMBER] in common\data\version.txt differs from the
    /// game's copy. Missing files or unreadable archives count as not outdated.
    /// </summary>
    public bool IsUpdateRpfOutdated(GtaVKeys? keys) => CompareUpdateRpfVersions(keys) == true;

    /// <summary>Returns no result when an existing archive cannot be read.</summary>
    public bool? CompareUpdateRpfVersions(GtaVKeys? keys)
    {
        var game = Path.Combine(GameRoot, UpdateRpfRelativePath);
        var mods = Path.Combine(Root, UpdateRpfRelativePath);
        if (!File.Exists(game) || !File.Exists(mods))
            return false;
        var a = ReadVersionNumber(game, keys);
        var b = ReadVersionNumber(mods, keys);
        return a == null || b == null ? null : a != b;
    }

    /// <summary>A cache key derived from the two archives' file sizes and timestamps.</summary>
    public string UpdateRpfTimeKey() => UpdateRpfTimeKeys().Current;

    /// <summary>Converts an OpenIV cache key when it describes the current files.</summary>
    public string? ConvertLegacyUpdateRpfTimeKey(string legacyKey)
    {
        var keys = UpdateRpfTimeKeys();
        return string.Equals(legacyKey, keys.Legacy, StringComparison.Ordinal) ? keys.Current : null;
    }

    (string Current, string? Legacy) UpdateRpfTimeKeys()
    {
        static (string Current, string? Legacy) Key(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    var created = info.CreationTimeUtc;
                    var modified = info.LastWriteTimeUtc;
                    return (FormattableString.Invariant($"{created.Ticks}_{modified.Ticks}_{info.Length}"),
                        created.ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture) + "_" +
                        modified.ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return ("missing", null);
        }
        var game = Key(Path.Combine(GameRoot, UpdateRpfRelativePath));
        var mods = Key(Path.Combine(Root, UpdateRpfRelativePath));
        return ($"{GameRoot}|{game.Current}%{mods.Current}",
            game.Legacy == null || mods.Legacy == null ? null : game.Legacy + "%" + mods.Legacy);
    }

    static string? ReadVersionNumber(string updateRpf, GtaVKeys? keys)
    {
        try
        {
            using var archive = Rpf7Archive.Open(updateRpf, keys);
            if (archive.Find("common\\data\\version.txt") is not Rpf7File file)
                return null;
            using var reader = new StreamReader(archive.OpenFile(file), detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
                if (line == "[VERSION_NUMBER]")
                    return reader.ReadLine();
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
