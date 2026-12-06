using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Services;

internal static class IvRadarMap
{
    internal sealed record Tile(Rect WorldBounds, BitmapSource Image);

    const int GridSize = 12;
    const int TileSize = 500;
    internal const int Extent = GridSize * TileSize / 2;

    internal static string ArchivePath(string gameFolder) => Path.Combine(gameFolder, "pc", "models", "cdimages", "radar.img");

    internal static IReadOnlyList<Tile> Read(string archivePath, LegacyArchiveSession session, CancellationToken cancellationToken)
    {
        var tiles = new Dictionary<int, Tile>();
        using var archive = session.Open(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(entry.Path);
            if (entry.IsDirectory || !name.StartsWith("radar", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(name.AsSpan(5, name.Length - 9), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                index >= GridSize * GridSize || tiles.ContainsKey(index))
                continue;

            try
            {
                var texture = WtdTextureDictionary.Load(archive.Extract(entry)).Dictionary.Textures.FirstOrDefault();
                if (texture == null)
                    continue;
                var pixels = BcDecoder.DecodeThumbnail(texture, 256, 256);
                var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32,
                    null, pixels.Bgra, pixels.Width * 4);
                image.Freeze();
                // Radar tile numbers advance east first, then south.
                var bounds = new Rect(index % GridSize * TileSize - Extent,
                    Extent - (index / GridSize + 1) * TileSize, TileSize, TileSize);
                tiles.Add(index, new Tile(bounds, image));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or OverflowException)
            {
                // A damaged tile can be omitted while the rest of the radar remains available.
            }
        }
        return tiles.Values.ToArray();
    }
}
