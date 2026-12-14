using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

/// <summary>
/// Replacing sounds of GTA VI's audio banks (<c>.awc</c> in audio.rpf's packs) in Edit mode. As for textures, the first
/// replacement in one of the game's own archives asks where to make it: its copy in the "mods" folder (recommended) or the
/// archive itself. The WAV file is converted to the sound's rate and channels and encoded as the bank's
/// own sounds are (<see cref="Gta6AwcWriter"/>) into the old sound's place, so the bank keeps its size and is written back
/// in place (verified in game 2026-12-10: the edited alarms.awc was loaded byte for byte).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The audio viewer's Replace sound for a GTA VI bank, in Edit mode; else null.</summary>
    Func<uint, string, Task<AwcContainer?>>? Gta6SoundReplace(BrowserNode node)
    {
        if (node is not Rpf9FileNode file || !IsEditMode || !CanReplaceGta6Entry(file))
            return null;
        string path = file.DisplayPath;
        return async (id, wave) =>
        {
            if (FindNode(path) is not Rpf9FileNode current)
            {
                AppMessageBox.Show($"{Path.GetFileName(path)} is no longer open.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
            if (!IsInGta6Mods(current))
            {
                if (await Gta6ModsTwin(current, "replaces the sound") is not { } twin)
                    return null;
                current = twin;
                path = twin.DisplayPath;
            }
            // The bank keeps its size (the game doesn't load one that grew): a sound too long for the old one's place is
            // offered shortened to what fits.
            Task<byte[]> Write(bool trim) => Task.Run(() =>
            {
                var sound = Gta6Sound.ReadWave(File.ReadAllBytes(wave));
                var data = current.Extract();
                var (rate, channels) = Gta6AwcWriter.FormatOf(data, id);
                return Gta6AwcWriter.ReplaceSound(data, id, sound.Convert(rate, channels), trim);
            });
            byte[] bank;
            try
            {
                try
                {
                    bank = await Write(trim: false);
                }
                catch (Gta6SoundTooLongException tooLong)
                {
                    if (tooLong.FitSeconds < 0.05 || AppMessageBox.Show(
                            $"{Path.GetFileName(wave)} is {tooLong.Seconds:0.##} s, and this sound's place in {current.Name} holds {tooLong.FitSeconds:0.##} s " +
                            "of it. The game loads a sound bank into memory of the bank's own size, so the bank can't grow.\n\n" +
                            $"Use the first {tooLong.FitSeconds:0.##} s?", "OpenSix - Replace sound", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    {
                        if (tooLong.FitSeconds < 0.05)
                            AppMessageBox.Show($"This sound's place in {current.Name} is too small for {Path.GetFileName(wave)}.", "OpenSix - Replace sound",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    bank = await Write(trim: true);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                AppMessageBox.Show($"The sound could not be replaced.\n\n{error.Message}", "OpenSix - Replace sound", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            string name = current.Name;
            if (!await WriteGta6Replacement(current, Rpf9Replacement.FromBytes(bank),
                    $"Sound 0x{id:X8} replaced in {name}" + (IsInGta6Mods(current) ? " (the copy in the \"mods\" folder)." : ".")))
                return null;
            return Gta6Awc.Load(bank, XmaDecoder.Find());
        };
    }
}
