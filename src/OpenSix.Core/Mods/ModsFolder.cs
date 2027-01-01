using System.Globalization;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6.Port;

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

    /// <summary>The mods folder: the game's own, unless another is given.</summary>
    public string Root { get; init; } = Path.Combine(Path.GetFullPath(gameRoot), FolderName);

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
    /// redirects and additions OpenSix writes (one manifest file per owner in <c>mods\opensix\redirects</c>).
    /// </summary>
    public bool LoadedByRunner { get; init; }

    /// <summary>OpenSix's plugin for larp: it stands in for the system's XInput DLL, which larp.exe loads from its own folder.</summary>
    public const string RunnerPluginFile = "xinput1_4.dll";

    /// <summary>
    /// OpenSix's ScriptHookVI.dll, shipped beside <see cref="RunnerPluginFile"/> and installed with it: *.asi plugins written
    /// for ScriptHookVI import it, and its functions forward to the runner plugin, which runs their scripts.
    /// </summary>
    public const string RunnerScriptHookFile = "ScriptHookVI.dll";

    /// <summary>Whether a file is OpenSix's ScriptHookVI.dll: its functions forward to the runner plugin.</summary>
    public static bool IsOpenSixScriptHook(string path) => FileContains(path, System.Text.Encoding.ASCII.GetBytes("xinput1_4.scriptRegister"));

    /// <summary>Whether an *.asi plugin is written for ScriptHookVI: it imports that by its name.</summary>
    public static bool UsesScriptHook(string plugin) => FileContains(plugin, System.Text.Encoding.ASCII.GetBytes(RunnerScriptHookFile));

    /// <summary>Where the runner's program is (larp's <c>bin</c> folder, with larp.exe), when known.</summary>
    public string? RunnerFolder { get; set; }

    /// <summary>The programs that run GTA VI, without .exe: larp, and VODKA and Tequila, forks of it.</summary>
    static readonly string[] Runners = ["larp", "vodka", "tequila"];

    /// <summary>The file names of <see cref="Runners"/>, as a file dialog's filter takes them.</summary>
    public static string RunnerPattern { get; } = string.Join(';', Runners.Select(name => name + ".exe"));

    /// <summary>Whether a folder holds a program that runs GTA VI.</summary>
    public static bool IsRunnerFolder(string? folder) => folder != null && Runners.Any(name => File.Exists(Path.Combine(folder, name + ".exe")));

    /// <summary>
    /// The runner's folder for the folder of its program. Tequila's native version runs a second tequila.exe, made in the folder
    /// "native" beside the first; the runner is the first.
    /// </summary>
    public static string? RunnerFolderOf(string? folder) =>
        "native".Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(folder) is { } above && IsRunnerFolder(above) ? above : folder;

    /// <summary>OpenSix's plugin is beside the runner (another program's <see cref="RunnerPluginFile"/> doesn't count).</summary>
    public bool IsRunnerPluginInstalled => RunnerFolder != null && IsOpenSixRunnerPlugin(Path.Combine(RunnerFolder, RunnerPluginFile));

    /// <summary>Whether a file is OpenSix's larp plugin: it names the manifest older versions read (<c>opensix-redirects.txt</c>, UTF-16), which every version still knows.</summary>
    public static bool IsOpenSixRunnerPlugin(string path) => FileContains(path, System.Text.Encoding.Unicode.GetBytes("opensix-redirects.txt"));

    /// <summary>
    /// Whether a file is an OpenSix larp plugin from before it made room in the game's stores for added files
    /// (plugins/larp/larp_stores.cpp): one that does names the store of particle dictionaries.
    /// </summary>
    public static bool KeepsStoreSizes(string path) =>
        IsOpenSixRunnerPlugin(path) && !FileContains(path, System.Text.Encoding.ASCII.GetBytes("PtFxAssetStore"));

    static bool FileContains(string path, byte[] marker) => ReadPlugin(path).AsSpan().IndexOf(marker) >= 0;

    // A plugin file's bytes; none when it isn't there, can't be read or is too big for one.
    static byte[] ReadPlugin(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length <= 64 << 20 ? File.ReadAllBytes(path) : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The version of the mod loader that this OpenSix comes with (OPENSIX_LOADER_VERSION in plugins/CMakeLists.txt).</summary>
    public static Version LoaderVersion { get; } = new(0, 10, 0);

    /// <summary>
    /// The oldest mod loader that reads what this OpenSix writes into a mods folder without copies of the game's files
    /// (<see cref="Archives.Rpf9.Rpf9Overlay"/>, <see cref="Formats.Gta6.Gta6LooseFile"/>). What is in mod packages can need a newer one
    /// (<see cref="Formats.Gta6.Packages.Gta6LoaderNeeds"/>).
    /// </summary>
    public static Version NeededLoader { get; } = new(0, 10, 0);

    /// <summary>The mod loader that this OpenSix comes with: it lies beside the app, and the command line in a folder of that.</summary>
    public static string ShippedLoader
    {
        get
        {
            string file = Path.Combine("plugins", "gta6-larp", RunnerPluginFile), beside = Path.Combine(AppContext.BaseDirectory, file);
            string above = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", file));
            return !File.Exists(beside) && File.Exists(above) ? above : beside;
        }
    }

    /// <summary>
    /// The version of OpenSix's mod loader for GTA VI, the larp plugin <paramref name="plugin"/>; null for a file that isn't
    /// one. It says its own since 0.10.0. The releases before had OpenSix's version, and builds of no release 1.0.0, which are
    /// told by what they can do.
    /// </summary>
    public static Version? LoaderVersionOf(string plugin)
    {
        if (!IsOpenSixRunnerPlugin(plugin))
            return null;
        var text = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(ReadPlugin(plugin));
        const string says = "OpenSix mod loader ";
        for (int at; (at = text.IndexOf(says)) >= 0;)
        {
            text = text[(at + says.Length)..];
            if (text.IndexOf('\0') is > 0 and < 16 and var end && Version.TryParse(text[..end], out var own))
                return own;
        }
        var file = FileVersionOf(plugin);
        return file < new Version(1, 0) ? new(file.Major, file.Minor, file.Build) : KeepsStoreSizes(plugin) ? new(0, 8, 0) : new(0, 9, 0);
    }

    /// <summary>The version of the mod loader a mods folder is read by; null when none was installed or started for it yet.</summary>
    public static Version? RecordedLoader(string modsFolder) =>
        RecordedRunner(modsFolder) is { } runner ? LoaderVersionOf(Path.Combine(runner, RunnerPluginFile)) : null;

    /// <summary>The version of OpenSix's plugin beside the runner; null when it isn't installed.</summary>
    public Version? RunnerPluginVersion => RunnerFolder == null ? null : LoaderVersionOf(Path.Combine(RunnerFolder, RunnerPluginFile));

    /// <summary>
    /// OpenSix's plugin beside the runner is older than <paramref name="plugin"/> (the copy this OpenSix ships), or the
    /// same version with other bytes (a newer build of it), or the <see cref="RunnerScriptHookFile"/> shipped beside
    /// <paramref name="plugin"/> is missing beside the runner or differs from the one there.
    /// </summary>
    public bool IsRunnerPluginOutdated(string plugin)
    {
        if (RunnerPluginVersion is not { } installed || LoaderVersionOf(plugin) is not { } offered)
            return false;
        if (installed != offered)
            return installed < offered;
        if (FileVersionOf(plugin) < FileVersionOf(Path.Combine(RunnerFolder!, RunnerPluginFile)))
            return false;
        string scriptHook = ShippedScriptHook(plugin);
        return !SameBytes(plugin, Path.Combine(RunnerFolder!, RunnerPluginFile)) ||
            (File.Exists(scriptHook) && !SameBytes(scriptHook, Path.Combine(RunnerFolder!, RunnerScriptHookFile)));
    }

    static string ShippedScriptHook(string plugin) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(plugin))!, RunnerScriptHookFile);

    /// <summary>Whether two files hold the same bytes; true when they can't be read, so a busy file is never "outdated".</summary>
    static bool SameBytes(string first, string second)
    {
        try
        {
            return File.Exists(second) && File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    static Version FileVersionOf(string path)
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    /// <summary>
    /// Takes OpenSix's plugin and its <see cref="RunnerScriptHookFile"/> away from the runner and puts back the files they
    /// replaced, if any. The mods and asi folders stay. Fails while the runner is running (the files are in use).
    /// </summary>
    public void UninstallRunnerPlugin()
    {
        if (RunnerFolder == null || !IsRunnerPluginInstalled)
            return;
        Uninstall(Path.Combine(RunnerFolder, RunnerPluginFile));
        string scriptHook = Path.Combine(RunnerFolder, RunnerScriptHookFile);
        if (IsOpenSixScriptHook(scriptHook))
            Uninstall(scriptHook);
    }

    static void Uninstall(string target)
    {
        File.Delete(target);
        if (File.Exists(target + ".opensix-backup"))
            File.Move(target + ".opensix-backup", target);
    }

    /// <summary>larp's own folder: the one above its bin folder (VODKA and Tequila keep everything beside their program).</summary>
    string? RunnerHome => RunnerFolder == null ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RunnerFolder));

    /// <summary>
    /// The game folder the runner is set to, read the way the plugin reads it: game_dir in larp's options.ini, else the
    /// first line of a game-dir.txt (larp's folder, then its bin folder). Null when none names one. The plugin also
    /// honours the OPENSIX_GAME_DIR and LARP_GAME_DIR variables of larp's own environment, which OpenSix can't see.
    /// </summary>
    public string? RunnerGameFolder()
    {
        if (RunnerFolder == null)
            return null;
        try
        {
            if (RunnerHome is { } home)
            {
                string options = Path.Combine(home, "options.ini");
                if (File.Exists(options))
                    foreach (string raw in File.ReadLines(options))
                    {
                        string line = raw.Trim().TrimStart('\uFEFF');
                        int equals = line.IndexOf('=');
                        if (line.Length > 0 && line[0] != ';' && equals > 0 &&
                            line[..equals].Trim().Equals("game_dir", StringComparison.OrdinalIgnoreCase) && line[(equals + 1)..].Trim() is { Length: > 0 } value)
                            return value;
                    }
            }
            foreach (string folder in new[] { RunnerHome, RunnerFolder })
                if (folder != null && Path.Combine(folder, "game-dir.txt") is var file && File.Exists(file) &&
                    File.ReadLines(file).FirstOrDefault()?.Trim().TrimStart('\uFEFF') is { Length: > 0 } named)
                    return named;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The runner reads a game folder other than this one (so what OpenSix puts in this mods folder won't load).</summary>
    public bool RunnerUsesOtherGame() => RunnerGameFolder() is { } folder &&
        !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), GameRoot, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sets game_dir in larp's options.ini to this game folder (adding the line, or the file, when missing).</summary>
    public void SetRunnerGameFolder()
    {
        if (RunnerHome is not { } home)
            throw new InvalidOperationException("The runner's folder is not known.");
        string options = Path.Combine(home, "options.ini");
        var lines = File.Exists(options) ? File.ReadAllLines(options).ToList() : [];
        int at = lines.FindIndex(raw => raw.Trim().TrimStart('\uFEFF') is var line && line.Length > 0 && line[0] != ';' &&
            line.IndexOf('=') is > 0 and var equals && line[..equals].Trim().Equals("game_dir", StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            lines[at] = $"game_dir = {GameRoot}";
        else
            lines.Add($"game_dir = {GameRoot}");
        File.WriteAllLines(options, lines);
    }

    /// <summary>The folder the plugin logs to (larp's logs folder, as the plugin picks it).</summary>
    public string? RunnerLogsFolder => RunnerFolder == null ? null
        : new[] { RunnerHome == null ? null : Path.Combine(RunnerHome, "logs"), Path.Combine(RunnerFolder, "logs") }
            .FirstOrDefault(folder => folder != null && Directory.Exists(folder)) ?? RunnerFolder;

    /// <summary>
    /// What the plugin reported the last time the game ran (logs\opensix-status.txt): its values and the problems it
    /// showed. Empty when the game hasn't run with a plugin that writes it.
    /// </summary>
    public (IReadOnlyDictionary<string, string> Values, IReadOnlyList<string> Problems) RunnerStatus()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        string? file = RunnerLogsFolder == null ? null : Path.Combine(RunnerLogsFolder, "opensix-status.txt");
        try
        {
            if (file != null && File.Exists(file))
                foreach (string line in File.ReadLines(file))
                    if (line.IndexOf('=') is > 0 and var equals)
                    {
                        if (line[..equals] == "problem")
                            problems.Add(line[(equals + 1)..]);
                        else
                            values[line[..equals]] = line[(equals + 1)..];
                    }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return (values, problems);
    }

    /// <summary>
    /// Where OpenSix's runner plugin loads *.asi plugins from (<c>&lt;game&gt;\asi</c>), once the runner has mapped the game.
    /// Without this folder it loads none.
    /// </summary>
    public string RunnerAsiFolder => Path.Combine(GameRoot, "asi");

    /// <summary>
    /// Puts OpenSix's plugin (<paramref name="plugin"/>), and the <see cref="RunnerScriptHookFile"/> shipped beside it,
    /// beside the runner, and makes the mods folder and the <see cref="RunnerAsiFolder"/>. Another program's file of either
    /// name there is kept as <c>&lt;name&gt;.opensix-backup</c> (once). Fails while the runner is running (the files are in use).
    /// The mods folder records where the plugin is (<see cref="RecordedRunner"/>), as the plugin itself does at each start.
    /// </summary>
    public void InstallRunnerPlugin(string plugin)
    {
        if (RunnerFolder == null)
            throw new InvalidOperationException("The runner's folder is not known.");
        Install(plugin, Path.Combine(RunnerFolder, RunnerPluginFile), IsOpenSixRunnerPlugin);
        string scriptHook = ShippedScriptHook(plugin);
        if (File.Exists(scriptHook))
            Install(scriptHook, Path.Combine(RunnerFolder, RunnerScriptHookFile), IsOpenSixScriptHook);
        RecordRunner();
        Directory.CreateDirectory(RunnerAsiFolder);
    }

    /// <summary>Whether the plugin beside the runner is this version or a newer one. A mods folder that didn't say so, as a new one doesn't, then does.</summary>
    public bool HasLoader(Version version)
    {
        if (RunnerPluginVersion is not { } installed || installed < version)
            return false;
        RecordRunner();
        return true;
    }

    /// <summary>Notes in the mods folder where its plugin is (<see cref="RecordedRunner"/>).</summary>
    public void RecordRunner()
    {
        string record = Path.Combine(Root, Gta6ModsPaths.LoaderRecord);
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, $"folder={RunnerFolder}\r\nversion={RunnerPluginVersion}\r\n");
    }

    static void Install(string source, string target, Func<string, bool> isOurs)
    {
        if (File.Exists(target) && !isOurs(target))
        {
            string backup = target + ".opensix-backup";
            if (!File.Exists(backup))
                File.Copy(target, backup);
        }
        File.Copy(source, target, overwrite: true);
    }

    /// <summary>
    /// The runner folder this mods folder's GTA VI plugin was last installed in or started from
    /// (<see cref="Gta6ModsPaths.LoaderRecord"/>), so a plugin copied beside the runner by hand is found too; null
    /// when there is none or the folder is gone.
    /// </summary>
    public static string? RecordedRunner(string modsFolder)
    {
        string record = Path.Combine(modsFolder, Gta6ModsPaths.LoaderRecord);
        try
        {
            if (!File.Exists(record))
                return null;
            foreach (string line in File.ReadAllLines(record))
                if (line.StartsWith("folder=", StringComparison.OrdinalIgnoreCase) && line[7..].Trim() is { Length: > 0 } folder && Directory.Exists(folder))
                    return folder;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The folder of a running larp, VODKA or Tequila, if one runs: the runner, found without asking.</summary>
    public static string? FindRunningRunner() => RunnerFolderOf(FindRunning(Runners));

    /// <summary>The folder of the first running program with one of these names (without .exe).</summary>
    internal static string? FindRunning(params string[] names)
    {
        foreach (var process in names.SelectMany(System.Diagnostics.Process.GetProcessesByName))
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
    /// overwritten. Returns the path of the copy. Cancelling leaves no partial copy behind.
    /// </summary>
    public string CopyToMods(string topLevelRelative, IProgress<double>? progress = null, CancellationToken cancellation = default) =>
        CopyArchive(topLevelRelative, replaceExisting: false, progress, cancellation);

    /// <summary>Stages the full update.rpf before replacing the mods copy.</summary>
    public string ReplaceUpdateRpf(IProgress<double>? progress = null, CancellationToken cancellation = default) =>
        CopyArchive(UpdateRpfRelativePath, replaceExisting: true, progress, cancellation);

    string CopyArchive(string topLevelRelative, bool replaceExisting, IProgress<double>? progress, CancellationToken cancellation)
    {
        var source = Path.Combine(GameRoot, topLevelRelative);
        var target = Path.Combine(Root, topLevelRelative);
        if (!replaceExisting && File.Exists(target))
            return target;
        // (Of what mods change in another version of the game's file, nothing goes into the copy.)
        if (!replaceExisting && Formats.Gta6.Gta6LooseFile.IsDirect(target))
            Formats.Gta6.Port.Gta6TextureEdits.Renew(GameRoot, Root, topLevelRelative, []);
        if (!replaceExisting && Formats.Gta6.Gta6LooseFile.IsDirect(target))
        {
            Formats.Gta6.Gta6LooseFile.WriteCopy(target);
            return target;
        }
        if (!replaceExisting && Archives.Rpf9.Rpf9Overlay.IsDirect(target))
        {
            Formats.Gta6.Port.Gta6ModsLayout.Prepare(Root);
            Archives.Rpf9.Rpf9Overlay.WriteCopy(target, progress, cancellation);
            return target;
        }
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
                    cancellation.ThrowIfCancellationRequested();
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
