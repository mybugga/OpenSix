using System.Windows;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>
/// Replace sound (GTA VI, in Edit mode): the chosen WAV file goes to the main window, which writes the sound into the bank
/// (its copy in the "mods" folder) and gives the bank as it now reads, shown in place of the old one.
/// </summary>
public partial class AudioViewerWindow
{
    readonly Func<uint, string, Task<AwcContainer?>>? replaceSound;

    async void ReplaceSound_Click(object sender, RoutedEventArgs e)
    {
        if (replaceSound is not { } replace || closed || preparing || exporting
            || Tracks.SelectedItem is not AudioChoice { TrackIndex: int index, Midi: null } choice)
            return;
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {choice.SortName}",
            Filter = "WAV files (*.wav)|*.wav|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        uint id = audio.Tracks[index].Id;
        StopPlayback();
        exporting = true;
        UpdateControls();
        Status.Text = "Replacing...";
        try
        {
            if (await replace(id, dialog.FileName) is { } replaced && !closed)
            {
                audio = replaced;
                ReloadTracks();
                Status.Text = $"{choice.SortName} replaced.";
            }
            else if (!closed)
                Status.Text = "";
        }
        finally
        {
            exporting = false;
            if (!closed)
                UpdateControls();
        }
    }
}
