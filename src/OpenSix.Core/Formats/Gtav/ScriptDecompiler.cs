using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// Decompiles GTA V .ysc scripts with the user's own copy of "GTA V Script Decompiler" (by njames93). OpenSix ships
/// none of that tool: it starts the executable from wherever the user keeps it and returns the file it writes, byte for
/// byte, so the code is exactly what the tool itself produces.
/// </summary>
/// <remarks>
/// The tool's command line takes one file and writes "&lt;file&gt;.c" (UTF-8 without a BOM, CR LF lines) and
/// "&lt;file&gt; native table.txt" beside it. It reads the script from decompressed resource data (an RSC7 header and
/// both segments, the ".ysc.full" layout), always exits with code 0 and reports failures on standard output. Its own
/// settings (number style, natives, RDR 2 mode and so on) and data files belong to the copy the user runs.
/// </remarks>
public sealed class ScriptDecompiler
{
    public const string ExecutableName = "GTA V Script Decompiler.exe";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    const string ErrorLine = "Error";
    const int HeaderSize = 16;

    public ScriptDecompiler(string executablePath, TimeSpan? timeout = null)
    {
        ExecutablePath = executablePath;
        Timeout = timeout ?? DefaultTimeout;
    }

    public string ExecutablePath { get; }
    public TimeSpan Timeout { get; }

    /// <summary>Where each run gets its own folder for the input and the tool's output; removed after the run.</summary>
    public string WorkRoot { get; init; } = Path.Combine(Path.GetTempPath(), "OpenSix", "ScriptDecompiler");

    /// <summary>Folders where a downloaded or built copy of the tool is looked for when none is configured.</summary>
    public static IEnumerable<string> KnownLocations
    {
        get
        {
            yield return Path.Combine(AppContext.BaseDirectory, "GTA V Script Decompiler");
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string parent in new[] { Path.Combine(documents, "GitHub"), documents, Path.Combine(profile, "Downloads"), Path.Combine(profile, "source", "repos") })
            {
                yield return Path.Combine(parent, "GTA-V-Script-Decompiler");
                yield return Path.Combine(parent, "GTA-V-Script-Decompiler-master");
            }
        }
    }

    /// <summary>The first copy of the tool found in <see cref="KnownLocations"/>, or null.</summary>
    public static string? Detect() => KnownLocations.Select(Resolve).FirstOrDefault(path => path != null);

    /// <summary>
    /// The tool's executable for a configured path: the .exe itself, a folder holding it, or the tool's source folder
    /// with a build under bin (the newest build wins). Null when there is none.
    /// </summary>
    public static string? Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (File.Exists(path))
                return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
            if (!Directory.Exists(path))
                return null;
            foreach (string project in new[] { path, Path.Combine(path, "GTA V Script Decompiler") })
            {
                string direct = Path.Combine(project, ExecutableName);
                if (File.Exists(direct))
                    return direct;
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
                var builds = new[] { "bin", "Release" }.Select(name => Path.Combine(project, name)).Where(Directory.Exists)
                    .SelectMany(folder => Directory.EnumerateFiles(folder, ExecutableName, options))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (builds != null)
                    return builds;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>
    /// The bytes the tool reads for a script: a compressed RSC7 file as stored in an archive becomes its header followed by
    /// the decompressed segments. Decompressed files and bare script data pass through unchanged.
    /// </summary>
    public static byte[] PrepareInput(byte[] script)
    {
        if (script.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(script) != Rsc7Resource.Magic)
            return script;
        long size;
        try
        {
            size = (long)Rsc7Resource.GetSegmentSize(BinaryPrimitives.ReadUInt32LittleEndian(script.AsSpan(8))) +
                Rsc7Resource.GetSegmentSize(BinaryPrimitives.ReadUInt32LittleEndian(script.AsSpan(12)));
        }
        catch (OverflowException)
        {
            throw new InvalidDataException("The script's resource header declares segments that are too large.");
        }
        if (script.Length == HeaderSize + size)
            return script;
        var resource = Rsc7Resource.Load(script);
        var full = new byte[HeaderSize + resource.Virtual.Length + resource.Physical.Length];
        script.AsSpan(0, HeaderSize).CopyTo(full);
        resource.Virtual.CopyTo(full, HeaderSize);
        resource.Physical.CopyTo(full, HeaderSize + resource.Virtual.Length);
        return full;
    }

    /// <summary>
    /// Runs the tool on a script (as extracted from its archive, or already decompressed) and returns the code file it
    /// writes, unchanged. Throws <see cref="ScriptDecompilerException"/> when the tool is missing, fails, times out or
    /// writes nothing, and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public async Task<byte[]> DecompileAsync(byte[] script, string name, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ExecutablePath))
            throw new ScriptDecompilerException($"GTA V Script Decompiler was not found at {ExecutablePath}.");
        byte[] input = PrepareInput(script);
        RemoveAbandonedFolders();
        string folder = Path.Combine(WorkRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // ".full" is the tool's own name for decompressed resource data; it writes the code to "<input>.c".
            string inputPath = Path.Combine(folder, SafeFileName(name) + ".full");
            await File.WriteAllBytesAsync(inputPath, input, cancellationToken).ConfigureAwait(false);
            var (exitCode, output) = await RunAsync(inputPath, cancellationToken).ConfigureAwait(false);
            string report = output.Trim();
            if (exitCode != 0)
                throw new ScriptDecompilerException($"GTA V Script Decompiler stopped with exit code {exitCode} on {name}." + Details(report));
            if (report.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith(ErrorLine, StringComparison.Ordinal)) is { } error)
                throw new ScriptDecompilerException($"GTA V Script Decompiler could not decompile {name}. {error}");
            string codePath = inputPath + ".c";
            if (!File.Exists(codePath) || new FileInfo(codePath).Length == 0)
                throw new ScriptDecompilerException($"GTA V Script Decompiler produced no output for {name}." + Details(report));
            return await File.ReadAllBytesAsync(codePath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await RemoveFolderAsync(folder).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes a run's folder. A virus scanner can hold the tool's fresh output open for a moment, which makes Windows
    /// refuse to remove the folder, so this tries a few times.
    /// </summary>
    static async Task RemoveFolderAsync(string folder)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    Trace.WriteLine($"The script decompiler's work folder {folder} could not be removed. {e.Message}");
                    return;
                }
            }
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    /// <summary>Removes folders left by runs that never finished, such as when OpenSix itself was ended mid-run.</summary>
    void RemoveAbandonedFolders()
    {
        try
        {
            if (!Directory.Exists(WorkRoot))
                return;
            var cutoff = DateTime.UtcNow - Timeout - TimeSpan.FromHours(1);
            foreach (var abandoned in new DirectoryInfo(WorkRoot).EnumerateDirectories().Where(folder => folder.LastWriteTimeUtc < cutoff))
                abandoned.Delete(recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"Old script decompiler work folders could not be removed. {e.Message}");
        }
    }

    async Task<(int ExitCode, string Output)> RunAsync(string inputPath, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath) ?? "",
        };
        start.ArgumentList.Add(inputPath);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new ScriptDecompilerException($"GTA V Script Decompiler could not be started. {e.Message}", e);
        }
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new ScriptDecompilerException($"GTA V Script Decompiler did not finish within {Timeout.TotalSeconds:N0} seconds.");
        }
        return (process.ExitCode, await output.ConfigureAwait(false) + await errors.ConfigureAwait(false));
    }

    static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            // Let it release the work folder before that is removed.
            process.WaitForExit(5000);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    static string Details(string report) => report.Length == 0 ? "" : "\n" + report;

    static string SafeFileName(string name)
    {
        string file = name.Replace('/', '\\').Split('\\')[^1];
        foreach (char invalid in Path.GetInvalidFileNameChars())
            file = file.Replace(invalid, '_');
        return file.Trim().TrimEnd('.') is { Length: > 0 } valid ? valid : "script.ysc";
    }
}

/// <summary>GTA V Script Decompiler is missing, failed, timed out or wrote no code.</summary>
public sealed class ScriptDecompilerException(string message, Exception? innerException = null) : IOException(message, innerException);
