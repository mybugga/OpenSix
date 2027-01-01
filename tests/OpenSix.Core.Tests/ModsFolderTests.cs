using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

public class ModsFolderTests
{
    static string MakeGame()
    {
        var root = Directory.CreateTempSubdirectory("opensix-game-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "update"));
        Rpf7Editor.Create(Path.Combine(root, "x64e.rpf")).Dispose();
        using (var update = Rpf7Editor.Create(Path.Combine(root, "update", "update.rpf")))
        {
            update.AddFile("common\\data\\version.txt", Encoding.ASCII.GetBytes("[VERSION_NUMBER]\r\n3095.0\r\n"));
            update.CreateNestedArchive("x64\\data\\lang\\american_rel.rpf");
        }
        return root;
    }

    [Fact]
    public void TwinPathsFollowTheTopLevelArchive()
    {
        var game = MakeGame();
        var mods = new ModsFolder(game);
        var nested = Path.Combine(game, "update", "update.rpf", "x64", "data", "lang", "american_rel.rpf");
        Assert.Equal((Path.Combine("update", "update.rpf"), "x64\\data\\lang\\american_rel.rpf"), mods.SplitArchiveLocation(nested));
        Assert.Equal(Path.Combine(game, "mods", "update", "update.rpf", "x64", "data", "lang", "american_rel.rpf"), mods.TwinOf(nested));
        Assert.Equal(Path.Combine(game, "mods", "x64e.rpf"), mods.TwinOf(Path.Combine(game, "x64e.rpf")));
        Assert.Null(mods.TwinOf(Path.Combine(game, "mods", "x64e.rpf")));
        Assert.Null(mods.SplitArchiveLocation(Path.Combine(Path.GetTempPath(), "elsewhere.rpf")));
    }

    [Fact]
    public void EditingIsBlockedOnlyWhenEveryConditionHolds()
    {
        var game = MakeGame();
        var mods = new ModsFolder(game);
        var original = Path.Combine(game, "x64e.rpf");
        Assert.True(mods.IsEditAllowed(original, notifyOutsideMods: true, editOnlyInMods: true)); // no plugin installed
        File.WriteAllBytes(Path.Combine(game, "OpenSix.asi"), []);
        Assert.False(mods.IsEditAllowed(original, true, true));
        Assert.True(mods.IsEditAllowed(original, true, false));
        Assert.True(mods.IsEditAllowed(original, false, true));
        Assert.True(mods.IsEditAllowed(Path.Combine(game, "mods", "x64e.rpf"), true, true));
        Assert.True(mods.IsEditAllowed(Path.Combine(Path.GetTempPath(), "other.rpf"), true, true));
    }

    [Fact]
    public void GameFilesOfARunnerGameAreEditableUnlessEditOnlyInMods()
    {
        // GTA VI: the mods copy is recommended, not required; "edit only in mods" blocks the game's own files even before the
        // runner's plugin is installed.
        var game = MakeGame();
        var mods = new ModsFolder(game) { LoadedByRunner = true };
        var original = Path.Combine(game, "x64e.rpf");
        Assert.True(mods.IsEditAllowed(original, notifyOutsideMods: true, editOnlyInMods: false));
        Assert.True(mods.IsEditAllowed(original, false, true));
        Assert.False(mods.IsEditAllowed(original, true, true));
        Assert.True(mods.IsEditAllowed(Path.Combine(game, "mods", "x64e.rpf"), true, true));
    }

    [Fact]
    public void RunnerPluginInstallMakesTheModsAndAsiFoldersAndKeepsAnotherXInput()
    {
        var game = MakeGame();
        var runner = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        File.WriteAllBytes(Path.Combine(runner, ModsFolder.RunnerPluginFile), [1, 2, 3]);
        var plugin = Path.Combine(runner, "plugin.dll");
        File.WriteAllBytes(plugin, Encoding.Unicode.GetBytes("opensix-redirects.txt"));
        var mods = new ModsFolder(game) { LoadedByRunner = true, RunnerFolder = runner };
        Assert.False(mods.IsPluginInstalled);
        Assert.Null(ModsFolder.RecordedRunner(mods.Root));

        mods.InstallRunnerPlugin(plugin);

        Assert.True(mods.IsPluginInstalled);
        Assert.True(Directory.Exists(mods.Root));
        Assert.Equal(runner, ModsFolder.RecordedRunner(mods.Root));
        Assert.Equal(Path.Combine(game, "asi"), mods.RunnerAsiFolder);
        Assert.True(Directory.Exists(mods.RunnerAsiFolder));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(runner, ModsFolder.RunnerPluginFile + ".opensix-backup")));
    }

    [Fact]
    public void RunnerPluginUninstallPutsBackTheXInputItReplaced()
    {
        var game = MakeGame();
        var runner = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        File.WriteAllBytes(Path.Combine(runner, ModsFolder.RunnerPluginFile), [1, 2, 3]);
        var plugin = Path.Combine(runner, "plugin.dll");
        File.WriteAllBytes(plugin, Encoding.Unicode.GetBytes("opensix-redirects.txt"));
        var mods = new ModsFolder(game) { LoadedByRunner = true, RunnerFolder = runner };
        mods.InstallRunnerPlugin(plugin);

        mods.UninstallRunnerPlugin();

        Assert.False(mods.IsPluginInstalled);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(runner, ModsFolder.RunnerPluginFile)));
        Assert.False(File.Exists(Path.Combine(runner, ModsFolder.RunnerPluginFile + ".opensix-backup")));
        Assert.True(Directory.Exists(mods.Root));
    }

    [Fact]
    public void RunnerPluginBringsItsScriptHookAndTakesItAwayAgain()
    {
        var game = MakeGame();
        var runner = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        var shipped = Directory.CreateTempSubdirectory("opensix-plugins-").FullName;
        var plugin = Path.Combine(shipped, ModsFolder.RunnerPluginFile);
        File.WriteAllBytes(plugin, Encoding.Unicode.GetBytes("opensix-redirects.txt"));
        File.WriteAllBytes(Path.Combine(shipped, ModsFolder.RunnerScriptHookFile), Encoding.ASCII.GetBytes("xinput1_4.scriptRegister"));
        var otherScriptHook = Path.Combine(runner, ModsFolder.RunnerScriptHookFile);
        File.WriteAllBytes(otherScriptHook, [4, 5, 6]);
        var mods = new ModsFolder(game) { LoadedByRunner = true, RunnerFolder = runner };

        mods.InstallRunnerPlugin(plugin);

        Assert.True(ModsFolder.IsOpenSixScriptHook(otherScriptHook));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(otherScriptHook + ".opensix-backup"));
        Assert.False(mods.IsRunnerPluginOutdated(plugin));
        File.Delete(otherScriptHook);
        Assert.True(mods.IsRunnerPluginOutdated(plugin));

        mods.InstallRunnerPlugin(plugin);
        mods.UninstallRunnerPlugin();

        Assert.Equal([4, 5, 6], File.ReadAllBytes(otherScriptHook));
        Assert.False(File.Exists(otherScriptHook + ".opensix-backup"));
    }

    // Since 0.10.0 the plugin says its own version; before, its file had OpenSix's (builds of no release 1.0.0).
    [Theory]
    [InlineData("0.4.0", "opensix-redirects.txt", "0.4.0")]
    [InlineData("0.9.1", "opensix-redirects.txt PtFxAssetStore", "0.9.1")]
    [InlineData("1.0.0", "opensix-redirects.txt", "0.8.0")]
    [InlineData("1.0.0", "opensix-redirects.txt PtFxAssetStore", "0.9.0")]
    [InlineData("1.0.0", "opensix-redirects.txt PtFxAssetStore|OpenSix mod loader |OpenSix mod loader 0.10.0", "0.10.0")]
    [InlineData("0.12.0", "opensix-redirects.txt|OpenSix mod loader 0.11.2", "0.11.2")]
    [InlineData("0.9.1", "another xinput1_4.dll", null)]
    public void TheModLoaderIsToldByItsVersion(string file, string says, string? version)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        MakePlugin(Path.Combine(folder, ModsFolder.RunnerPluginFile), file, says);
        var mods = new ModsFolder(MakeGame()) { LoadedByRunner = true, RunnerFolder = folder };
        Assert.Null(ModsFolder.RecordedLoader(mods.Root));
        Assert.Equal(version, ModsFolder.LoaderVersionOf(Path.Combine(folder, ModsFolder.RunnerPluginFile))?.ToString());
        Assert.Equal(version, mods.RunnerPluginVersion?.ToString());

        Directory.CreateDirectory(Path.Combine(mods.Root, "opensix", "state"));
        File.WriteAllText(Path.Combine(mods.Root, "opensix", "state", "loader.txt"), $"folder={folder}\n");
        Assert.Equal(version, ModsFolder.RecordedLoader(mods.Root)?.ToString());
    }

    [Fact]
    public void AnOlderPluginIsNotOfferedAsAnUpdate()
    {
        var runner = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        var shipped = Directory.CreateTempSubdirectory("opensix-plugins-").FullName;
        string installed = Path.Combine(runner, ModsFolder.RunnerPluginFile), plugin = Path.Combine(shipped, ModsFolder.RunnerPluginFile);
        var mods = new ModsFolder(MakeGame()) { LoadedByRunner = true, RunnerFolder = runner };
        bool IsOffered(string from, string fromLoader, string to, string toLoader)
        {
            MakePlugin(installed, from, "opensix-redirects.txt|OpenSix mod loader " + fromLoader);
            MakePlugin(plugin, to, "opensix-redirects.txt|OpenSix mod loader " + toLoader);
            return mods.IsRunnerPluginOutdated(plugin);
        }

        Assert.True(IsOffered("0.10.0", "0.10.0", "0.11.0", "0.11.0"));
        Assert.True(IsOffered("0.10.0", "0.10.0", "0.11.0", "0.10.0"));
        Assert.False(IsOffered("0.11.0", "0.10.0", "0.10.0", "0.10.0"));
        Assert.False(IsOffered("0.10.0", "0.11.0", "0.11.0", "0.10.0"));
        Assert.False(IsOffered("0.10.0", "0.10.0", "0.10.0", "0.10.0"));
    }

    // A small .dll with a file version, and what the plugin's own has in it: the parts are UTF-16 texts, after a space ASCII.
    // (Written at once: a virus scanner that looks at a new .dll keeps Windows from changing the resources in it.)
    static void MakePlugin(string path, string file, string says)
    {
        var parts = Version.Parse(file);
        byte[] plugin = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "xunit.abstractions.dll"));
        // (VS_FIXEDFILEINFO, by its signature.)
        var version = plugin.AsSpan(plugin.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xBD, 0x04, 0xEF, 0xFE]));
        BinaryPrimitives.WriteUInt32LittleEndian(version[8..], (uint)(parts.Major << 16 | parts.Minor));
        BinaryPrimitives.WriteUInt32LittleEndian(version[12..], (uint)parts.Build << 16);
        var output = new MemoryStream();
        output.Write(plugin);
        foreach (string part in says.Split('|'))
            output.Write([.. new byte[-output.Length & 1], .. Encoding.Unicode.GetBytes(part + "\0")]);
        if (says.Contains("PtFxAssetStore", StringComparison.Ordinal))
            output.Write(Encoding.ASCII.GetBytes("PtFxAssetStore"));
        File.WriteAllBytes(path, output.ToArray());
    }

    [Fact]
    public void RunnerGameFolderIsReadAndSetLikeThePluginReadsIt()
    {
        var game = MakeGame();
        var home = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        var bin = Directory.CreateDirectory(Path.Combine(home, "bin")).FullName;
        var mods = new ModsFolder(game) { LoadedByRunner = true, RunnerFolder = bin };
        Assert.Null(mods.RunnerGameFolder());
        Assert.False(mods.RunnerUsesOtherGame());

        File.WriteAllText(Path.Combine(home, "game-dir.txt"), game + "\r\n");
        Assert.Equal(game, mods.RunnerGameFolder());
        Assert.False(mods.RunnerUsesOtherGame());

        // options.ini wins over game-dir.txt; comment lines don't count.
        File.WriteAllText(Path.Combine(home, "options.ini"), "; game_dir = C:\\not\\this\r\ngame_dir = C:\\other game\r\nframe_rate = 60\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal(@"C:\other game", mods.RunnerGameFolder());
        Assert.True(mods.RunnerUsesOtherGame());

        mods.SetRunnerGameFolder();
        Assert.False(mods.RunnerUsesOtherGame());
        var lines = File.ReadAllLines(Path.Combine(home, "options.ini"));
        Assert.Contains("; game_dir = C:\\not\\this", lines);
        Assert.Contains("frame_rate = 60", lines);
    }

    [Fact]
    public void RunnerStatusReadsWhatThePluginReported()
    {
        var game = MakeGame();
        var home = Directory.CreateTempSubdirectory("opensix-larp-").FullName;
        var bin = Directory.CreateDirectory(Path.Combine(home, "bin")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(home, "logs")).FullName;
        var mods = new ModsFolder(game) { LoadedByRunner = true, RunnerFolder = bin };
        Assert.Empty(mods.RunnerStatus().Problems);

        File.WriteAllText(Path.Combine(logs, "opensix-status.txt"), $"plugin=1.2.3\r\ngame_dir={game}\r\nbuild=unsupported\r\nproblem=This GTA VI build is not supported.\r\n");
        var (values, problems) = mods.RunnerStatus();

        Assert.Equal(logs, mods.RunnerLogsFolder);
        Assert.Equal("1.2.3", values["plugin"]);
        Assert.Equal("unsupported", values["build"]);
        Assert.Equal(["This GTA VI build is not supported."], problems);
    }

    [Fact]
    public void CopyNeverOverwritesAndUpdateRpfVersionsCompare()
    {
        var game = MakeGame();
        var mods = new ModsFolder(game);
        var copy = mods.CopyToMods(Path.Combine("update", "update.rpf"));
        Assert.True(File.Exists(copy));
        Assert.False(mods.IsUpdateRpfOutdated(keys: null));

        // A title update changes the game's version; the mods copy keeps the old one.
        using (var update = Rpf7Editor.Open(Path.Combine(game, "update", "update.rpf"), keys: null))
            update.AddFile("common\\data\\version.txt", Encoding.ASCII.GetBytes("[VERSION_NUMBER]\r\n3258.0\r\n"));
        Assert.True(mods.IsUpdateRpfOutdated(keys: null));

        long before = new FileInfo(copy).Length;
        File.WriteAllBytes(copy, new byte[7]);
        mods.CopyToMods(Path.Combine("update", "update.rpf")); // existing copy is kept
        Assert.Equal(7, new FileInfo(copy).Length);
        Assert.NotEqual(7, before);
    }

    [Fact]
    public void RefreshingUpdateKeepsExistingArchiveUntilTheCopyCanBeCommitted()
    {
        var game = MakeGame();
        try
        {
            var mods = new ModsFolder(game);
            string source = Path.Combine(game, ModsFolder.UpdateRpfRelativePath);
            string target = mods.CopyToMods(ModsFolder.UpdateRpfRelativePath);
            byte[] previous = File.ReadAllBytes(target);
            using (var update = Rpf7Editor.Open(source, keys: null))
                update.AddFile("common\\data\\version.txt", "[VERSION_NUMBER]\r\n3258.0\r\n"u8.ToArray());

            Assert.Throws<IOException>(() => mods.ReplaceUpdateRpf(new InterruptedCopy()));
            Assert.Equal(previous, File.ReadAllBytes(target));
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.opensix-copy"));
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read);
                var error = Record.Exception(() => mods.ReplaceUpdateRpf());
                Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
                Assert.Equal(previous, File.ReadAllBytes(target));
                Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.opensix-copy"));
            }

            Assert.Equal(target, mods.ReplaceUpdateRpf());
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(target));
            Assert.False(mods.IsUpdateRpfOutdated(null));
        }
        finally
        {
            Directory.Delete(game, recursive: true);
        }
    }

    [Fact]
    public void WarnsAcrossTextEncodingsAndInvalidatesImportedTimestamps()
    {
        var game = MakeGame();
        try
        {
            var mods = new ModsFolder(game);
            string source = Path.Combine(game, ModsFolder.UpdateRpfRelativePath);
            string target = mods.CopyToMods(ModsFolder.UpdateRpfRelativePath);
            var timestamp = new DateTime(2026, 1, 15, 11, 8, 9, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(target, timestamp);
            string nativeKey = $"{NativeTimeKey(source)}%{NativeTimeKey(target)}";
            string key = mods.UpdateRpfTimeKey();
            Assert.Equal(key, mods.ConvertLegacyUpdateRpfTimeKey(nativeKey));
            File.SetLastWriteTimeUtc(target, timestamp.AddMilliseconds(50));
            Assert.NotEqual(key, mods.UpdateRpfTimeKey());
            File.SetLastWriteTimeUtc(target, timestamp.AddSeconds(5));
            Assert.Null(mods.ConvertLegacyUpdateRpfTimeKey(nativeKey));

            using (var update = Rpf7Editor.Open(target, keys: null))
                update.AddFile("common\\data\\version.txt", [.. Encoding.Unicode.GetPreamble(),
                    .. Encoding.Unicode.GetBytes("[VERSION_NUMBER]\r3258.0\r")]);
            Assert.True(mods.IsUpdateRpfOutdated(null));
            File.Delete(target);
            Assert.False(mods.IsUpdateRpfOutdated(null));
            Assert.Null(mods.ConvertLegacyUpdateRpfTimeKey(nativeKey));
        }
        finally
        {
            Directory.Delete(game, recursive: true);
        }

        static string NativeTimeKey(string path) =>
            File.GetCreationTimeUtc(path).ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture) + "_" +
            File.GetLastWriteTimeUtc(path).ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture);
    }

    sealed class InterruptedCopy : IProgress<double>
    {
        public void Report(double value) => throw new IOException("The test interrupted a copy after data was written.");
    }

    [Fact]
    public void EditPathReachesNestedArchives()
    {
        var game = MakeGame();
        var lang = Path.Combine(game, "update", "update.rpf", "x64", "data", "lang", "american_rel.rpf");
        using (var edit = Rpf7EditPath.Open(lang, keys: null))
        {
            Assert.Same(edit.Editor.Root, edit.Item);
            edit.Editor.AddFile("american.gxt2", Encoding.ASCII.GetBytes(new string('x', 5000)));
        }
        using (var edit = Rpf7EditPath.Open(Path.Combine(game, "update", "update.rpf", "common", "data"), keys: null))
            Assert.Equal("common\\data", edit.Item.Path);
        using var location = Rpf7Path.Open(Path.Combine(lang, "american.gxt2"), keys: null);
        Assert.Equal(5000, location.Archive.Extract((Rpf7File)location.Entry).Length);
        Assert.Equal("3095.0", ReadVersion(Path.Combine(game, "update", "update.rpf")));
    }

    [Theory]
    [InlineData("larp.exe", true)]
    [InlineData("vodka.exe", true)]
    [InlineData("tequila.exe", true)]
    [InlineData("tequila-launcher.exe", false)]
    public void AFolderWithAProgramThatRunsTheGameIsARunners(string program, bool runs)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-runner-").FullName;
        Assert.False(ModsFolder.IsRunnerFolder(folder));
        File.WriteAllText(Path.Combine(folder, program), "");
        Assert.Equal(runs, ModsFolder.IsRunnerFolder(folder));
        Assert.Equal(runs, ModsFolder.RunnerPattern.Split(';').Contains(program));
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void TequilasNativeProgramBelongsToTheFolderAbove()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-runner-").FullName;
        var native = Directory.CreateDirectory(Path.Combine(folder, "native")).FullName;
        File.WriteAllText(Path.Combine(native, "tequila.exe"), "");
        Assert.Equal(native, ModsFolder.RunnerFolderOf(native));
        File.WriteAllText(Path.Combine(folder, "tequila.exe"), "");
        Assert.Equal(folder, ModsFolder.RunnerFolderOf(native));
        Assert.Equal(folder, ModsFolder.RunnerFolderOf(folder));
        Assert.Null(ModsFolder.RunnerFolderOf(null));
        Directory.Delete(folder, recursive: true);
    }

    // Under a name of its own: a stand-in called larp, vodka or tequila would make OpenSix think the game is open.
    [Fact]
    public void ARunningProgramIsFoundByItsWholeName()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-runner-").FullName;
        var name = "opensix-standin-" + Guid.NewGuid().ToString("N");
        var program = Path.Combine(folder, name + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), program);
        Assert.Null(ModsFolder.FindRunning(name));
        // Without a command it waits for its input, which ends with the test.
        var start = new ProcessStartInfo(program) { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using (var process = Process.Start(start)!)
        {
            try
            {
                // Its first output says that it has started up: before that its path may not be readable yet.
                Assert.NotEqual(-1, process.StandardOutput.Read());
                Assert.Equal(folder, ModsFolder.FindRunning("opensix-none", name), ignoreCase: true);
                Assert.Null(ModsFolder.FindRunning(name[..^1]));
            }
            finally
            {
                process.Kill();
                process.WaitForExit();
            }
        }
        Assert.Null(ModsFolder.FindRunning(name));
        Directory.Delete(folder, recursive: true);
    }

    static string ReadVersion(string updateRpf)
    {
        using var archive = Rpf7Archive.Open(updateRpf, keys: null);
        var text = Encoding.ASCII.GetString(archive.Extract((Rpf7File)archive.Find("common/data/version.txt")!));
        return text.Split("\r\n")[1];
    }
}
