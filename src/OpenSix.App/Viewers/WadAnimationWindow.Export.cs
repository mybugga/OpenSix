using System.IO;
using System.Windows;
using OpenSix.Core.Formats.GtaIv;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class WadAnimationWindow
{
    bool exportingClip;

    void UpdateClipExport() => ExportClip.IsEnabled = !exportingClip && Animations.SelectedItem is AnimationRow;

    async void ExportClip_Click(object sender, RoutedEventArgs e)
    {
        if (exportingClip || Animations.SelectedItem is not AnimationRow row)
            return;
        string name = row.Animation.Name;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            name = $"animation_{row.Animation.Hash:X8}";
        var dialog = new SaveFileDialog
        {
            Title = "Export animation clip",
            Filter = "openFormats animation dictionary (*.oad)|*.oad",
            FileName = name + ".oad",
            DefaultExt = ".oad",
            OverwritePrompt = false,
        };
        try
        {
            if (dialog.ShowDialog(this) != true)
                return;
            string path = dialog.FileName;
            exportingClip = true;
            UpdateClipExport();
            ExportStatus.Content = $"Exporting {row.Animation.Name}…";
            await Task.Run(() => WadOpenFormats.ExportClip(path, dictionary, row.Animation, resolveTrackValue));
            ExportStatus.Content = $"Exported {Path.GetFileName(path)}";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or ArgumentException or OverflowException)
        {
            ExportStatus.Content = error.Message;
        }
        finally
        {
            exportingClip = false;
            UpdateClipExport();
        }
    }
}
