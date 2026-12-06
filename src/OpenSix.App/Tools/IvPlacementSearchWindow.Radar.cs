using System.IO;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

public partial class IvPlacementSearchWindow
{
    CancellationTokenSource? radarLoad;
    Task? radarTask;
    IReadOnlyList<IvRadarMap.Tile> radarTiles = [];

    async Task LoadRadarAsync()
    {
        string archivePath = IvRadarMap.ArchivePath(gameFolder);
        if (!File.Exists(archivePath) || radarLoad != null)
            return;

        using var cancellation = new CancellationTokenSource();
        radarLoad = cancellation;
        try
        {
            var tiles = await Task.Run(() => IvRadarMap.Read(archivePath, session, cancellation.Token), cancellation.Token);
            if (!closed)
            {
                radarTiles = tiles;
                Plot.SetRadarTiles(tiles);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            if (!closed)
                Plot.ToolTip = $"Radar map unavailable. {error.Message}";
        }
        finally
        {
            radarLoad = null;
        }
    }
}
