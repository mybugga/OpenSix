using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

/// <summary>
/// Replacing sounds of GTA VI's audio banks (<c>.awc</c> in audio.rpf's packs) in Edit mode. The WAV file is converted to the
/// sound's rate and channels and encoded as the bank's own sounds are (<see cref="Gta6AwcWriter"/>) into the old sound's
/// place, so the bank keeps its size (verified in game 2026-12-10: the edited alarms.awc was loaded byte for byte).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The audio viewer's Replace sound for a GTA VI bank, in Edit mode; else null.</summary>
    Func<uint, string, Task<AwcContainer?>>? Gta6SoundReplace(BrowserNode node)
    {
        if (node is not Rpf9FileNode file || !CanReplaceGta6Entry(file))
            return null;
        string path = file.DisplayPath;
        return async (id, wave) =>
        {
            if (await Gta6FileToChange(path) is not { } current)
                return null;
            path = current.DisplayPath;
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
            return await WriteGta6Replacement(current, Rpf9Replacement.FromBytes(bank), $"0x{id:X8}") ? Gta6Awc.Load(bank, XmaDecoder.Find()) : null;
        };
    }
}
