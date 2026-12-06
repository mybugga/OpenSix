using System.Buffers.Binary;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenRdr2Collision(BrowserNode node)
    {
        if (!node.Name.EndsWith(".ybn", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            if (node is DiskFileNode disk)
            {
                using var input = disk.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Span<byte> signature = stackalloc byte[4];
                if (input.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) != signature.Length ||
                    BinaryPrimitives.ReadUInt32LittleEndian(signature) != Rsc8Resource.Magic)
                    return false;
            }
            else if (node is not Rpf8FileNode { IsResource: true })
                return false;

            if (ReadBytes(node) is { } bytes)
            {
                var session = node.Ancestors().OfType<DiskFolderNode>()
                    .FirstOrDefault(folder => folder.ArchiveSession != null)?.ArchiveSession ?? Rdr2;
                var resource = session?.ReadResource(bytes) ?? Rsc8Resource.Load(bytes);
                new Viewers.SpatialViewerWindow(node.Name, CollisionBound.Load(resource), settings)
                    { Owner = Application.Current.MainWindow }.Show();
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
