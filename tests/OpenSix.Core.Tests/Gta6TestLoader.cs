using System.Runtime.CompilerServices;
using System.Text;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

/// <summary>The mod loader that the tests' mods folders are read by: the one that is needed, unless a test puts another there.</summary>
static class Gta6TestLoader
{
    [ModuleInitializer]
    internal static void UseNeeded() => Gta6ModsArchive.LoaderOf = mods => File.Exists(Path.Combine(mods, Gta6ModsPaths.LoaderRecord)) ? ModsFolder.RecordedLoader(mods) : ModsFolder.NeededLoader;

    /// <summary>Has a mods folder read by a loader of this version, or by none, whose runner is in <paramref name="runner"/>.</summary>
    public static void Put(string mods, string runner, string? version)
    {
        Directory.CreateDirectory(runner);
        string plugin = Path.Combine(runner, ModsFolder.RunnerPluginFile), record = Path.Combine(mods, Gta6ModsPaths.LoaderRecord);
        File.Delete(plugin);
        if (version != null)
            File.WriteAllBytes(plugin, Encoding.Unicode.GetBytes($"opensix-redirects.txt\0OpenSix mod loader {version}\0"));
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, $"folder={runner}\n");
    }
}
