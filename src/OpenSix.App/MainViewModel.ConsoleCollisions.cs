using System.Buffers.Binary;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenConsoleCollision(BrowserNode node)
    {
        try
        {
            if (!TryGetConsoleCollision(node, out var platform, out bool dictionary))
                return false;
            var file = ReadConsoleCollision(node, platform, dictionary);
            if (file.Entries.Count == 0)
                throw new InvalidDataException(file.Issues.FirstOrDefault() ?? "The collision dictionary is empty.");
            var viewer = dictionary ? new SpatialViewerWindow(node.Name, file.Entries, settings, MetaNames.HashValue)
                : new SpatialViewerWindow(node.Name, file.Entries[0].Bound, settings);
            viewer.Title = $"{node.Name} - {ConsoleCollisionPlatformName(platform)} Collision Viewer";
            viewer.Owner = Application.Current.MainWindow;
            if (file.Issues.Count > 0)
                viewer.Status.ToolTip = string.Join(Environment.NewLine, file.Issues);
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewConsoleCollision(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !TryGetConsoleCollision(node, out var platform, out bool dictionary))
            return false;
        var file = ReadConsoleCollision(node, platform, dictionary);
        var lines = new List<string> { summary, "", $"{ConsoleCollisionPlatformName(platform)} collision" };
        if (dictionary)
            lines.Add($"{file.Entries.Count:N0} collision {(file.Entries.Count == 1 ? "bound" : "bounds")}");
        foreach (var (hash, bound) in file.Entries)
        {
            string name = dictionary ? $"{MetaNames.HashValue(hash) ?? $"0x{hash:X8}"} · " : "";
            lines.Add(name + bound.Type + (bound.Children.Count > 0 ? $" · {bound.Children.Count:N0} children" : ""));
        }
        lines.AddRange(file.Issues);
        PreviewText = string.Join('\n', lines);
        return true;
    }

    bool TryGetConsoleCollision(BrowserNode node, out Rpf7Platform platform, out bool dictionary)
    {
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        dictionary = extension is ".cbd" or ".xbd" or ".ybd";
        var nativePlatform = extension switch
        {
            ".cbn" or ".cbd" => Rpf7Platform.PlayStation3,
            ".xbn" or ".xbd" => Rpf7Platform.Xbox360,
            _ => Rpf7Platform.Pc,
        };
        bool alias = extension is ".ybn" or ".ybd";
        platform = nativePlatform;
        if (nativePlatform == Rpf7Platform.Pc && !alias)
            return false;

        if (node is ArchiveFileNode archive)
        {
            platform = archive.Owner.Archive.Platform;
            return platform is (Rpf7Platform.PlayStation3 or Rpf7Platform.Xbox360) && (alias || platform == nativePlatform) &&
                archive.File is Rpf7ResourceFile resource && resource.Version == ConsoleCollisionFile.ResourceVersion;
        }
        if (alias)
            platform = Game?.ArchivePlatform ?? Rpf7Platform.Pc;
        if (node is not DiskFileNode disk || platform is not (Rpf7Platform.PlayStation3 or Rpf7Platform.Xbox360))
            return false;

        Span<byte> header = stackalloc byte[16];
        using var input = disk.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return input.ReadAtLeast(header, header.Length, false) == header.Length &&
            BinaryPrimitives.ReadUInt32BigEndian(header) == Rsc7Resource.Magic &&
            BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == ConsoleCollisionFile.ResourceVersion;
    }

    static ConsoleCollisionFile ReadConsoleCollision(BrowserNode node, Rpf7Platform platform, bool dictionary) =>
        ConsoleCollisionFile.Load(ReadBytes(node) ?? throw new InvalidDataException("The console collision data is unavailable."), platform, dictionary);

    static string ConsoleCollisionPlatformName(Rpf7Platform platform) => platform == Rpf7Platform.PlayStation3 ? "PlayStation 3" : "Xbox 360";
}
