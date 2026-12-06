using System.IO;
using System.Windows;
using OpenSix.App.Services;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    CancellationTokenSource? legacyKeyScan;

    public LegacyArchiveSession? LegacyArchives { get; private set; }

    void InitializeLegacyArchives(GameInstallation game)
    {
        legacyKeyScan?.Cancel();
        legacyKeyScan = null;
        LegacyArchives = game.UsesLegacyArchives ? new LegacyArchiveSession(game) : null;
    }

    async void DiscoverLegacyArchiveKey()
    {
        if (LegacyArchives is not { HasKey: false } session)
            return;
        using var scan = new CancellationTokenSource();
        legacyKeyScan = scan;
        try
        {
            bool found = await Task.Run(() => session.DiscoverKey(scan.Token), scan.Token);
            if (found && !IsBusy && ReferenceEquals(session, LegacyArchives))
                RefreshAfterExternalChange();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(session, LegacyArchives))
                StatusMessage = "Could not read the archive key from the game executable. " + e.Message;
        }
        finally
        {
            if (ReferenceEquals(scan, legacyKeyScan))
            {
                legacyKeyScan = null;
                UpdateNotifications();
            }
        }
    }

    async void ImportLegacyArchiveData()
    {
        if (LegacyArchives is not { } session || IsBusy || Application.Current.MainWindow is not { } owner)
            return;
        bool maxPayne = session.Kind == GameKind.MaxPayne3;
        var dialog = new OpenFileDialog
        {
            Title = "Import archive data",
            Filter = maxPayne
                ? "Archive or name data|*.dat;*.bin;*.txt;OpenIV.exe|AES key file|*.dat;*.bin|Plain-text filename list|*.txt|OpenIV audio and text lists|OpenIV.exe"
                : "Archive key or filename list|*.dat;*.bin;*.txt;OpenIV.exe|AES key file|*.dat;*.bin|Plain-text filename list|*.txt|OpenIV filename list|OpenIV.exe",
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        IsBusy = true;
        try
        {
            string file = dialog.FileName;
            string message = await Task.Run(() =>
            {
                switch (Path.GetExtension(file).ToLowerInvariant())
                {
                    case ".exe" when maxPayne:
                        int tracks = session.ImportMaxPayneAudioNames(file);
                        int labels = session.ImportMaxPayneTextNames(file);
                        return labels == 0 ? $"Imported {tracks:N0} audio track names." :
                            $"Imported {tracks:N0} audio track names and {labels:N0} text labels.";
                    case ".exe": return $"Imported {session.ImportOpenIvNames(file):N0} archive filenames.";
                    case ".txt": return $"Imported {session.ImportNames(file):N0} archive filenames.";
                    default:
                        session.ImportKey(file);
                        return "Archive key imported and verified.";
                }
            });
            if (ReferenceEquals(session, LegacyArchives))
                RefreshAfterExternalChange();
            StatusMessage = message;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusMessage = "Archive data could not be imported.";
            AppMessageBox.Show(owner, e.Message, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
