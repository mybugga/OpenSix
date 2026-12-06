using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public sealed class ScriptDecompilerTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("opensix-script-decompiler-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string WorkRoot => Path.Combine(root, "work");

    /// <summary>A stand-in for the tool: a batch file run with the input path, as the real executable is.</summary>
    ScriptDecompiler FakeEngine(string body, TimeSpan? timeout = null)
    {
        string path = Path.Combine(root, $"engine-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(path, "@echo off\r\n" + body + "\r\n");
        return new ScriptDecompiler(path, timeout) { WorkRoot = WorkRoot };
    }

    bool WorkRootIsEmpty => !Directory.Exists(WorkRoot) || !Directory.EnumerateFileSystemEntries(WorkRoot).Any();

    /// <summary>An RSC7 file as stored in an archive: header, then the DEFLATE-compressed 8 KB virtual segment.</summary>
    static (byte[] Stored, byte[] Segment) CompressedScript()
    {
        var segment = new byte[0x2000];
        for (int i = 0; i < segment.Length; i++)
            segment[i] = (byte)(i * 7 + (i >> 5));
        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x37435352);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 10);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (1u << 27) | 4); // one page of 0x200 << 4 bytes
        file.Write(header);
        using (var deflate = new DeflateStream(file, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(segment);
        return (file.ToArray(), segment);
    }

    [Fact]
    public void PrepareInputDecompressesStoredResourcesBehindTheirHeader()
    {
        var (stored, segment) = CompressedScript();

        byte[] input = ScriptDecompiler.PrepareInput(stored);

        Assert.Equal(stored[..16], input[..16]);
        Assert.Equal(segment, input[16..]);
        Assert.Same(input, ScriptDecompiler.PrepareInput(input));
    }

    [Fact]
    public void PrepareInputPassesBareScriptDataThrough()
    {
        byte[] bare = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11];
        Assert.Same(bare, ScriptDecompiler.PrepareInput(bare));
    }

    [Fact]
    public void ResolveFindsTheExecutableFromItsFolderOrTheSourceFolder()
    {
        string source = Path.Combine(root, "GTA-V-Script-Decompiler-master");
        string older = Path.Combine(source, "GTA V Script Decompiler", "bin", "Debug", "net9.0-windows", ScriptDecompiler.ExecutableName);
        string newer = Path.Combine(source, "GTA V Script Decompiler", "bin", "Release", "net9.0-windows", ScriptDecompiler.ExecutableName);
        foreach (string exe in new[] { older, newer })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllBytes(exe, [0x4D, 0x5A]);
        }
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-1));

        Assert.Equal(newer, ScriptDecompiler.Resolve(source));
        Assert.Equal(newer, ScriptDecompiler.Resolve(Path.Combine(source, "GTA V Script Decompiler")));
        Assert.Equal(older, ScriptDecompiler.Resolve(Path.GetDirectoryName(older)));
        Assert.Equal(older, ScriptDecompiler.Resolve($"\"{older}\""));
        Assert.Null(ScriptDecompiler.Resolve(Path.Combine(source, "missing")));
        Assert.Null(ScriptDecompiler.Resolve(Path.Combine(root, "readme.txt")));
        Assert.Null(ScriptDecompiler.Resolve(" "));
    }

    [Fact]
    public async Task ReturnsTheEngineOutputUnchangedAndRemovesItsWorkFolder()
    {
        var (stored, segment) = CompressedScript();
        // The fake engine "decompiles" by copying its input, so the result shows what the engine was given.
        var engine = FakeEngine("copy /b \"%~1\" \"%~1.c\" >nul\r\necho All done ^& saved!");

        byte[] code = await engine.DecompileAsync(stored, "test.ysc");

        Assert.Equal(stored[..16], code[..16]);
        Assert.Equal(segment, code[16..]);
        Assert.True(WorkRootIsEmpty);
    }

    [Fact]
    public async Task ReportsTheEngineErrorLine()
    {
        var engine = FakeEngine("echo Error decompiling script Arithmetic operation resulted in an overflow.\r\necho All done ^& saved!");

        var error = await Assert.ThrowsAsync<ScriptDecompilerException>(() => engine.DecompileAsync(CompressedScript().Stored, "broken.ysc"));

        Assert.Contains("broken.ysc", error.Message);
        Assert.Contains("overflow", error.Message);
        Assert.True(WorkRootIsEmpty);
    }

    [Fact]
    public async Task ReportsANonZeroExitCode()
    {
        var engine = FakeEngine("echo Unhandled exception 1>&2\r\nexit /b 3");

        var error = await Assert.ThrowsAsync<ScriptDecompilerException>(() => engine.DecompileAsync(CompressedScript().Stored, "crash.ysc"));

        Assert.Contains("exit code 3", error.Message);
        Assert.Contains("Unhandled exception", error.Message);
    }

    [Fact]
    public async Task ReportsMissingOutput()
    {
        var engine = FakeEngine("echo All done ^& saved!");

        var error = await Assert.ThrowsAsync<ScriptDecompilerException>(() => engine.DecompileAsync(CompressedScript().Stored, "empty.ysc"));

        Assert.Contains("produced no output", error.Message);
    }

    [Fact]
    public async Task ReportsAMissingEngine()
    {
        var engine = new ScriptDecompiler(Path.Combine(root, "missing", ScriptDecompiler.ExecutableName)) { WorkRoot = WorkRoot };

        var error = await Assert.ThrowsAsync<ScriptDecompilerException>(() => engine.DecompileAsync(CompressedScript().Stored, "a.ysc"));

        Assert.Contains("was not found", error.Message);
    }

    [Fact]
    public async Task StopsAnEngineThatRunsPastTheTimeout()
    {
        var engine = FakeEngine("ping -n 30 127.0.0.1 >nul", TimeSpan.FromSeconds(1));
        var clock = Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<ScriptDecompilerException>(() => engine.DecompileAsync(CompressedScript().Stored, "slow.ysc"));

        Assert.Contains("did not finish", error.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
        Assert.True(WorkRootIsEmpty);
    }

    [Fact]
    public async Task CancellationStopsTheEngine()
    {
        var engine = FakeEngine("ping -n 30 127.0.0.1 >nul");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.DecompileAsync(CompressedScript().Stored, "slow.ysc", cancel.Token));

        Assert.True(WorkRootIsEmpty);
    }

    static string LegacyFolder => Environment.GetEnvironmentVariable("OPENSIX_GTAV_LEGACY") ?? "";
    static string LegacyScripts => Path.Combine(LegacyFolder, @"update\update2.rpf\x64\levels\gta5\script\script_rel.rpf");
    static GtaVKeys? Keys => GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys) ? keys : null;
    static string? InstalledEngine =>
        ScriptDecompiler.Resolve(Environment.GetEnvironmentVariable("OPENSIX_SCRIPT_DECOMPILER")) ?? ScriptDecompiler.Detect();

    sealed class EngineAndGameFactAttribute : FactAttribute
    {
        public EngineAndGameFactAttribute()
        {
            if (InstalledEngine == null)
                Skip = "GTA V Script Decompiler is not installed.";
            else if (!File.Exists(Path.Combine(LegacyFolder, @"update\update2.rpf")) || Keys == null)
                Skip = "GTA V Legacy and its archive keys are not installed.";
        }
    }

    /// <summary>The wrapper's output for stock scripts matches the tool's own command line run on the same script.</summary>
    [EngineAndGameFact]
    public async Task StockScriptsMatchTheEnginesOwnCommandLine()
    {
        var engine = new ScriptDecompiler(InstalledEngine!) { WorkRoot = WorkRoot };
        using var location = Rpf7Path.Open(LegacyScripts, Keys);
        foreach (string name in new[] { "activity_creator_prototype_launcher.ysc", "af_intro_t_sandy.ysc" })
        {
            var file = location.Archive.Entries.OfType<Rpf7ResourceFile>().Single(entry => entry.Name == name);
            byte[] stored = location.Archive.Extract(file);

            byte[] wrapped = await engine.DecompileAsync(stored, name);

            string direct = Path.Combine(root, name + ".full");
            File.WriteAllBytes(direct, ScriptDecompiler.PrepareInput(stored));
            var start = new ProcessStartInfo(engine.ExecutablePath) { UseShellExecute = false, RedirectStandardOutput = true };
            start.ArgumentList.Add(direct);
            using (var process = Process.Start(start)!)
            {
                await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();
            }
            Assert.Equal(File.ReadAllBytes(direct + ".c"), wrapped);
            Assert.True(wrapped.Length > 1000, name);
        }
        Assert.True(WorkRootIsEmpty);
    }
}
