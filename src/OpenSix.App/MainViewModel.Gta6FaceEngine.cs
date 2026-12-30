using System.IO;
using System.Text;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Shows a GTA VI face engine or compute graph resource read-only as XML in the text viewer: a facial identity
    /// (<c>.zfid</c>), a facial tangent-space table (<c>.ztsl</c>), a compute graph (<c>.zcg</c>), its constants
    /// (<c>.zcgc</c>) or a compute scheme (<c>.zcps</c>).
    /// </summary>
    bool TryOpenGta6FaceEngine(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } file || !Gta6FaceEngine.IsFaceEngineKind(entry.Flags))
            return false;
        try
        {
            var data = file.Extract();
            var xml = Gta6FaceEngine.Describe(entry.Flags, data, flags, node.Name, hash => Gta6MetadataNames().HashValue(hash));
            var viewer = Viewers.TextViewerWindow.CreateGta6MetadataViewer(settings, node.Name, data, xml, Gta6FaceEngine.ContentKind(entry.Flags));
            viewer.Owner = Application.Current.MainWindow;
            viewer.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    bool TryPreviewGta6FaceEngine(BrowserNode node)
    {
        if (node.Size is not <= 256 * 1024 || node is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } file ||
            !Gta6FaceEngine.IsFaceEngineKind(entry.Flags))
            return false;
        string text = Encoding.UTF8.GetString(Gta6FaceEngine.Describe(entry.Flags, file.Extract(), flags, node.Name, hash => Gta6MetadataNames().HashValue(hash)));
        PreviewText = text[..Math.Min(text.Length, 8192)];
        return true;
    }
}
