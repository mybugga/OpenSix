using System.IO;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>What the GTA VI tool windows do with a finished particle effect: installing it to the mods folder.</summary>
static class ParticleOutput
{
    public const string Archive = "data.rpf";

    /// <param name="label">What the in-game menu calls it.</param>
    public static async Task Install(ToolJob job, string gameFolder, Rpf9Keys keys, Gta6BuiltParticles built, string label, IProgress<Gta6ImportProgress> progress, CancellationToken cancellation)
    {
        progress.Report(new($"Adding {built.Dictionary} to {Archive}", 0.9));
        string mods = Path.Combine(gameFolder, ModsFolder.FolderName);
        job.WriteAll(await Task.Run(() =>
        {
            Gta6ModsArchive.Ready(gameFolder, mods, Archive, keys);
            return Gta6ParticleInstaller.Install(mods, keys, built, label);
        }, cancellation));
    }
}
