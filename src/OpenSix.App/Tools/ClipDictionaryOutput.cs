using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>A clip dictionary made by a tool window, ready to be saved or installed.</summary>
/// <param name="Scene">How its peds and objects stand together (<see cref="Gta6SceneFile"/>).</param>
sealed record BuiltClipDictionary(string Name, byte[] Data, ulong Flags, IReadOnlyList<Gta6ImportedClip> Clips, string? Scene = null)
{
    /// <summary>The effects made for the scene, with what the in-game menu calls each.</summary>
    public IReadOnlyList<(Gta6BuiltParticles Built, string Label)> Effects { get; init; } = [];
}

/// <summary>What the animation windows do with a clip dictionary they made: install it into the mods folder, or save it.</summary>
static class ClipDictionaryOutput
{
    const string ClipArchive = "anim.rpf";

    /// <summary>Adds the dictionary to the mods folder's anim.rpf and its clips to the in-game menu, and its scene's effects.</summary>
    public static async Task Install(ToolJob job, string gameFolder, Rpf9Keys keys, BuiltClipDictionary built,
        IReadOnlyList<(string Clip, string Label)> catalog, IProgress<Gta6ImportProgress> progress, CancellationToken cancellation)
    {
        string mods = Path.Combine(gameFolder, ModsFolder.FolderName);
        progress.Report(new($"Adding {built.Name} to {ClipArchive}", 0.5));
        job.WriteAll(await Task.Run(() =>
        {
            Gta6ModsArchive.Need(mods, built.Effects.Count > 0 ? [ClipArchive, ParticleOutput.Archive] : [ClipArchive]);
            if (built.Effects.Count > 0)
                Gta6ParticleInstaller.RequireRoom(gameFolder, mods, keys, [.. built.Effects.Select(effect => effect.Built.Dictionary)]);
            Gta6ModsArchive.Ready(gameFolder, mods, ClipArchive, keys);
            return Gta6AnimationImporter.Install(mods, keys, built.Name, built.Data, built.Flags, catalog, scene: built.Scene);
        }, cancellation));
        foreach (var (effect, label) in built.Effects)
            await ParticleOutput.Install(job, gameFolder, keys, effect, label, progress, cancellation);
        job.Write("Restart the game to load it.");
    }

    /// <summary>Saves the dictionary where the user picks; the file's name, or null when cancelled or when it can't be written, which is said.</summary>
    public static string? Save(Window owner, ToolJob job, BuiltClipDictionary built)
    {
        var dialog = new SaveFileDialog { Title = "Save the clip dictionary", FileName = built.Name + ".zcd", Filter = "GTA VI clip dictionary (*.zcd)|*.zcd" };
        if (dialog.ShowDialog(owner) != true)
            return null;
        try
        {
            File.WriteAllBytes(dialog.FileName, built.Data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(owner, error.Message, owner.Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        job.Write($"Wrote {dialog.FileName} ({built.Data.Length:N0} bytes, page flags {built.Flags:X16}).");
        return Path.GetFileName(dialog.FileName);
    }
}
