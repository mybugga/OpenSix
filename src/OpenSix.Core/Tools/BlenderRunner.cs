using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSix.Core.Tools;

/// <summary>What a Blender install can do for the model porter.</summary>
/// <param name="Version">Blender's version (e.g. 5.3.0); null when it would not start.</param>
/// <param name="Sollumz">The Sollumz add-on's version when it is enabled, else null.</param>
/// <param name="PyMateria">Whether Sollumz's optional PyMateria library (binary GTA V files) imports.</param>
public sealed record BlenderStatus(string ExecutablePath, string? Version, string? Sollumz, bool PyMateria, string? Problem)
{
    public static readonly Version Minimum = new(4, 2);

    public bool VersionOk => System.Version.TryParse(Version, out var version) && version >= Minimum;
    /// <summary>Everything the porter needs is there.</summary>
    public bool Ready => VersionOk && Sollumz != null && PyMateria;
}

/// <summary>
/// Finds Blender, checks what the model porter needs in it (Blender 4.2+, the Sollumz add-on, its PyMateria library) and
/// runs the porter's scripts in it (<c>blender --background [file.blend] --python script.py -- args</c>), their output
/// streamed and the process tree killed on cancel. The scripts ship inside OpenSix and are written out to the data folder.
/// </summary>
public static class BlenderRunner
{
    /// <summary>The Sollumz release the porter is made for (Blender's extension platform name).</summary>
    public const string SollumzReleases = "https://github.com/Sollumz/Sollumz/releases";

    /// <summary>Blender executables found on this PC, newest first: the BLENDER variable, Program Files, Steam.</summary>
    public static IReadOnlyList<string> Find()
    {
        var found = new List<string>();
        if (Environment.GetEnvironmentVariable("BLENDER") is { Length: > 0 } variable && File.Exists(variable))
            found.Add(variable);
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            string foundation = Path.Combine(root, "Blender Foundation");
            if (Directory.Exists(foundation))
                found.AddRange(Directory.EnumerateDirectories(foundation, "Blender*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, "blender.exe")).Where(File.Exists));
        }
        foreach (var steam in new[] { @"C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe", @"C:\Program Files\Steam\steamapps\common\Blender\blender.exe" })
            if (File.Exists(steam))
                found.Add(steam);
        return [.. found.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Checks a Blender install (starts it in the background with a probe script; a few seconds).</summary>
    public static async Task<BlenderStatus> ProbeAsync(string blender, CancellationToken cancellation = default)
    {
        if (!File.Exists(blender))
            return new BlenderStatus(blender, null, null, false, "Blender was not found there.");
        try
        {
            var lines = new List<string>();
            int exit = await RunAsync(blender, "probe.py", [], null, lines.Add, cancellation, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            var json = lines.LastOrDefault(line => line.StartsWith("OPENSIX_PROBE ", StringComparison.Ordinal));
            if (json == null)
                return new BlenderStatus(blender, null, null, false, $"Blender did not answer the probe (exit {exit}).");
            using var document = JsonDocument.Parse(json["OPENSIX_PROBE ".Length..]);
            var root = document.RootElement;
            return new BlenderStatus(blender, root.GetProperty("version").GetString(),
                root.TryGetProperty("sollumz", out var sollumz) && sollumz.ValueKind == JsonValueKind.String ? sollumz.GetString() : null,
                root.TryGetProperty("pymateria", out var pymateria) && pymateria.GetBoolean(), null);
        }
        catch (Exception error) when (error is Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            return new BlenderStatus(blender, null, null, false, error.Message);
        }
    }

    /// <summary>Installs (and enables) the Sollumz add-on from its release zip, as a user extension.</summary>
    public static async Task<IReadOnlyList<string>> InstallSollumzAsync(string blender, string zip, CancellationToken cancellation = default)
    {
        var lines = new List<string>();
        var start = Start(blender, ["--command", "extension", "install-file", "-r", "user_default", "-e", zip]);
        await RunProcessAsync(start, lines.Add, cancellation, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        return lines;
    }

    /// <summary>
    /// Runs one of the porter's scripts in Blender, in the background: <paramref name="blendFile"/> opened first when given;
    /// each output line goes to <paramref name="output"/>. Gives Blender's exit code.
    /// </summary>
    public static Task<int> RunAsync(string blender, string script, IReadOnlyList<string> arguments, string? blendFile,
        Action<string> output, CancellationToken cancellation = default, TimeSpan? timeout = null)
    {
        var args = new List<string> { "--background" };
        if (blendFile != null)
            args.Add(blendFile);
        // A script that raises exits with 1 (Blender's own exit code is 0 otherwise).
        args.AddRange(["--python-exit-code", "1", "--python", ScriptPath(script), "--"]);
        args.AddRange(arguments);
        return RunProcessAsync(Start(blender, args), output, cancellation, timeout ?? TimeSpan.FromMinutes(30));
    }

    /// <summary>A script's path in the data folder (written out of OpenSix the first time, per OpenSix build).</summary>
    public static string ScriptPath(string script)
    {
        var assembly = typeof(BlenderRunner).Assembly;
        string resource = "OpenSix.Blender." + script;
        using var stream = assembly.GetManifestResourceStream(resource) ?? throw new FileNotFoundException($"OpenSix has no Blender script {script}.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        string folder = Path.Combine(AppDataFolder.Path, "blender-scripts", Convert.ToHexString(SHA256.HashData(bytes))[..12]);
        string path = Path.Combine(folder, script);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, bytes);
        }
        return path;
    }

    static ProcessStartInfo Start(string blender, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(blender) ?? "",
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    static async Task<int> RunProcessAsync(ProcessStartInfo start, Action<string> output, CancellationToken cancellation, TimeSpan timeout)
    {
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            cancellation.ThrowIfCancellationRequested();
            throw new TimeoutException($"Blender did not finish within {timeout.TotalMinutes:N0} minutes.");
        }
        process.WaitForExit();   // flush the output events
        return process.ExitCode;
    }
}
