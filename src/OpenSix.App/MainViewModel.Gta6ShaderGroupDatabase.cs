using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Shows a GTA VI shader group database (<c>.sgd5</c>) read-only in the text viewer as an XML listing: its programs
    /// per stage (name, code size, hash), shared constant buffers and parameters, and every effect's techniques, passes,
    /// parameters and constant buffers. The file (up to 271 MB) is read as a stream, skipping the shader code.
    /// </summary>
    bool TryOpenGta6ShaderGroupDatabase(BrowserNode node)
    {
        if (!IsGta6ShaderGroupDatabase(node))
            return false;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            byte[] xml;
            using (var input = node is DiskFileNode disk ? File.OpenRead(disk.Info.FullName) : ((ArchiveContentNode)node).OpenFile())
                xml = Gta6ShaderGroupDatabase.Read(input).ToXml(hash => MetaNames.HashValue(hash));
            // The viewer's hex view shows its "original" bytes; a database this large stays out of memory.
            byte[] original = node.Size is <= 16 * 1024 * 1024 && ReadBytes(node) is { } data ? data : xml;
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, original, xml);
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
        return true;
    }

    bool IsGta6ShaderGroupDatabase(BrowserNode node) => node switch
    {
        Rpf9FileNode { Entry: { IsResource: false, DetectedExtension: "sgd5" } } => true,
        DiskFileNode => Game is { Kind: GameKind.GtaVi } && node.Name.EndsWith(".sgd5", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}
