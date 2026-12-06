using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class AudioViewerWindow
{
    async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        if (closed || preparing || exporting)
            return;
        var dialog = new OpenFolderDialog { Title = "Export audio tracks to folder" };
        if (dialog.ShowDialog(this) != true)
            return;

        AwcPlaybackMode? combinedMode = sender == ExportAllChannels || sender == ExportChannels ? null
            : sender == ExportAllStereo || sender == ExportStereo ? AwcPlaybackMode.Stereo
            : sender == ExportAllMono || sender == ExportMono ? AwcPlaybackMode.Mono : AwcPlaybackMode.Multichannel;
        await ExportAllAsync(dialog.FolderName, combinedMode);
    }

    internal async Task ExportAllAsync(string folder, AwcPlaybackMode? combinedMode)
    {
        if (closed || preparing || exporting)
            return;
        var choices = Tracks.Items.OfType<AudioChoice>().ToArray();
        bool includeCombined = combinedMode.HasValue && audio.CanPlayCombined;
        var rows = choices.Where(choice => choice.Midi != null || (choice.TrackIndex == null) == includeCombined).ToArray();
        exporting = true;
        Status.Text = "Exporting audio…";
        UpdateControls();
        var progress = new Progress<int>(count =>
        {
            if (!closed && exporting)
                Status.Text = $"Exporting audio · {count:N0} of {rows.Length:N0}";
        });
        try
        {
            var (written, skipped, firstError) = await Task.Run(() =>
                ExportTracks(folder, rows, combinedMode.GetValueOrDefault(AwcPlaybackMode.Multichannel), progress));
            if (!closed)
                Status.Text = $"Exported {written:N0} audio files to {folder}." +
                    (skipped > 0 ? $" Skipped {skipped:N0}." : "") +
                    (firstError != null ? $" {firstError}" : "");
        }
        finally
        {
            exporting = false;
            if (!closed)
                UpdateControls();
        }
    }

    /// <summary>
    /// Renders the rows side by side (XMA, which an external decoder handles, one at a time), then names the files in row
    /// order, so names that clash are numbered as they would be one by one.
    /// </summary>
    (int Written, int Skipped, string? FirstError) ExportTracks(string folder, AudioChoice[] rows, AwcPlaybackMode mode,
        IProgress<int> progress)
    {
        var pending = new string?[rows.Length];
        var errors = new string?[rows.Length];
        int rendered = 0;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = audio.Tracks.Any(track => track.Codec == AwcCodec.Xma) ? 1 : Environment.ProcessorCount,
        };
        try
        {
            Parallel.For(0, rows.Length, options, index =>
            {
                var choice = rows[index];
                progress.Report(Interlocked.Increment(ref rendered));
                if (!choice.CanExport)
                    return;
                string path = Path.Combine(folder, $".opensix-{Guid.NewGuid():N}.tmp");
                try
                {
                    WriteExportFile(path, choice, mode);
                    pending[index] = path;
                }
                catch (Exception error) when (IsExportError(error))
                {
                    errors[index] = $"{choice.SortName}: {error.Message}";
                    DeleteTemporaryFile(path);
                }
            });
        }
        catch (AggregateException error)
        {
            foreach (string? path in pending)
                if (path != null)
                    DeleteTemporaryFile(path);
            ExceptionDispatchInfo.Throw(error.InnerExceptions[0]);
        }

        int written = 0;
        int skipped = 0;
        string? firstError = null;
        for (int index = 0; index < rows.Length; index++)
        {
            var choice = rows[index];
            if (pending[index] is not { } path)
            {
                skipped++;
                firstError ??= errors[index];
                continue;
            }
            try
            {
                MoveExportFile(path, folder, choice);
                written++;
            }
            catch (Exception error) when (IsExportError(error))
            {
                skipped++;
                firstError ??= $"{choice.SortName}: {error.Message}";
            }
            finally
            {
                DeleteTemporaryFile(path);
            }
        }
        return (written, skipped, firstError);
    }

    static bool IsExportError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        NotSupportedException or InvalidOperationException or OverflowException or ArgumentException;

    static void MoveExportFile(string pending, string folder, AudioChoice choice)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string stem = new string(choice.SortName.Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray()).Trim().TrimEnd('.', ' ');
        if (stem.Length == 0)
            stem = "track";
        string device = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" ||
            device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(device[3]))
            stem = "_" + stem;

        string extension = choice.Midi == null ? ".wav" : ".mid";
        for (int suffix = 1; ; suffix++)
        {
            string name = suffix == 1 ? stem : $"{stem} ({suffix})";
            string destination = Path.Combine(folder, name + extension);
            if (File.Exists(destination) || Directory.Exists(destination))
                continue;
            try
            {
                File.Move(pending, destination);
                return;
            }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination))
            {
                // Another export used this name while the audio was rendering.
            }
        }
    }
}
