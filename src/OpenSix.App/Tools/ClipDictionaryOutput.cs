using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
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

    /// <summary>
    /// Asks before one of the game's archives is copied into a mods folder that has none, which the first install needs;
    /// true when the install can go on.
    /// </summary>
    public static bool ConfirmCopy(Window owner, string gameFolder, string archive = ClipArchive)
    {
        if (File.Exists(ModsCopy(gameFolder, archive)))
            return true;
        double size = new FileInfo(Path.Combine(gameFolder, archive)).Length / (double)(1L << 30);
        return AppMessageBox.Show(owner, $"The mods folder has no copy of {archive} yet. Copy the game's (about {size:N1} GB) into it now? " +
            "The game's own file stays as it is.", owner.Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    /// <summary>Adds the dictionary to the mods folder's anim.rpf and its clips to the in-game menu, and its scene's effects.</summary>
    public static async Task Install(ToolJob job, string gameFolder, Rpf9Keys keys, BuiltClipDictionary built,
        IReadOnlyList<(string Clip, string Label)> catalog, IProgress<Gta6ImportProgress> progress, CancellationToken cancellation)
    {
        string mods = Path.Combine(gameFolder, ModsFolder.FolderName);
        if (built.Effects.Count > 0)
            await Task.Run(() => Gta6ParticleInstaller.RequireRoom(gameFolder, mods, keys, [.. built.Effects.Select(effect => effect.Built.Dictionary)]), cancellation);
        await CopyArchive(gameFolder, ClipArchive, progress, cancellation);
        progress.Report(new($"Adding {built.Name} to {ClipArchive}", 0.9));
        job.WriteAll(await Task.Run(() => Gta6AnimationImporter.Install(mods, keys, built.Name, built.Data, built.Flags, catalog, scene: built.Scene), cancellation));
        foreach (var (effect, label) in built.Effects)
            await ParticleOutput.Install(job, gameFolder, keys, effect, label, progress, cancellation);
        job.Write("Restart the game to load it.");
    }

    /// <summary>Copies one of the game's archives into the mods folder when it isn't there.</summary>
    public static async Task CopyArchive(string gameFolder, string archive, IProgress<Gta6ImportProgress> progress, CancellationToken cancellation)
    {
        if (!File.Exists(ModsCopy(gameFolder, archive)))
            await Task.Run(() => new ModsFolder(gameFolder).CopyToMods(archive,
                new Progress<double>(fraction => progress.Report(new($"Copying {archive} into the mods folder", fraction))), cancellation), cancellation);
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

    static string ModsCopy(string gameFolder, string archive) => Path.Combine(gameFolder, ModsFolder.FolderName, archive);
}
