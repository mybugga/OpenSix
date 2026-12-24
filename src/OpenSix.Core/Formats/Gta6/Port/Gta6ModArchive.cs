using System.Diagnostics;
using System.IO.Compression;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The archives GTA V mods are shared in, for every porter: .zip and .oiv (a zip too) are read here, .rar and .7z with the tar
/// that comes with Windows.
/// </summary>
static class Gta6ModArchive
{
    public static bool IsArchive(string name) => IsZip(name) || NeedsTar(name);

    public static bool IsZip(string name) => Path.GetExtension(name).ToLowerInvariant() is ".zip" or ".oiv";

    static bool NeedsTar(string name) => Path.GetExtension(name).ToLowerInvariant() is ".rar" or ".7z";

    /// <summary>The paths of the files in <paramref name="archive"/>.</summary>
    public static IReadOnlyList<string> Names(string archive)
    {
        if (!IsZip(archive))
            return WithPlainName(archive, file => Tar(archive, Path.GetTempPath(), "-tf", file))
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(name => !name.EndsWith('/')).ToList();
        using var zip = ZipFile.OpenRead(archive);
        return [.. zip.Entries.Where(entry => entry.Name.Length > 0).Select(entry => entry.FullName)];
    }

    /// <summary>Unpacks <paramref name="archive"/> into the folder <paramref name="into"/>, which exists.</summary>
    public static void Unpack(string archive, string into)
    {
        if (IsZip(archive))
            ZipFile.ExtractToDirectory(archive, into);
        else
            WithPlainName(archive, file => Tar(archive, into, "-xf", file));
    }

    /// <summary>Unpacks <paramref name="archive"/> into a folder that is there only while <paramref name="read"/> reads it.</summary>
    public static void Unpacked(string archive, Action<string> read)
    {
        string folder = Path.Combine(Path.GetTempPath(), $"opensix-mod-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            Unpack(archive, folder);
            read(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // tar takes only file names of the system's code page: an archive of another name is read as a copy.
    static string WithPlainName(string archive, Func<string, string> read)
    {
        string file = Path.GetFullPath(archive);
        if (Ascii(file))
            return read(file);
        string copy = Path.Combine(Path.GetTempPath(), $"opensix-mod-{Guid.NewGuid():N}{Path.GetExtension(file)}");
        File.Copy(file, copy);
        try
        {
            return read(copy);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    static bool Ascii(string text) => text.All(char.IsAscii);

    // Runs in the folder it unpacks into, for the same reason. Without input it can't wait for a password.
    static string Tar(string archive, string folder, params string[] arguments)
    {
        string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(tar))
            throw new NotSupportedException($"Unpack {Path.GetFileName(archive)} and give its folder: this Windows has no tar.exe to open it with.");
        var start = new ProcessStartInfo(tar, arguments)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"{Path.GetFileName(archive)} could not be unpacked ({errors.Result.Trim()}). Unpack it yourself and give its folder.");
        return output;
    }
}
