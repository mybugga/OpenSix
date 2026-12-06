using System.IO;
using System.Text;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Rdr2;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenRdr2Metadata(BrowserNode node)
    {
        var read = Rdr2MetadataReader(node);
        if (read == null)
            return false;
        try
        {
            if (ReadBytes(node) is not { } data)
                return false;
            var document = read(data);
            var viewer = Viewers.TextViewerWindow.CreateRdr2MetadataViewer(settings, node.Name, data, document.Xml);
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
            if (document.Issues.Count != 0)
                StatusMessage = $"{node.Name} contains {document.Issues.Count:N0} fields that could not be decoded.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewRdr2Metadata(BrowserNode node)
    {
        if (node.Size is not <= 256 * 1024 || Rdr2MetadataReader(node) is not { } read || ReadBytes(node) is not { } data)
            return false;
        var document = read(data);
        var xml = Encoding.UTF8.GetString(document.Xml);
        PreviewText = xml[..Math.Min(xml.Length, 8192)].TrimStart('\uFEFF');
        return true;
    }

    Func<byte[], Rdr2MetadataDocument>? Rdr2MetadataReader(BrowserNode node)
    {
        if (!Rdr2MetadataDocument.IsMetadataName(node.Name))
            return null;
        var session = Rdr2ContentSession(node);
        return node is Rpf8FileNode || session != null ? Rdr2MetadataReader(node.Name, session) : null;
    }

    Rdr2ArchiveSession? Rdr2ContentSession(BrowserNode node) => node switch
    {
        DiskFileNode { Parent: DiskFolderNode folder } => folder.ArchiveSession,
        Rpf8FileNode => node.Ancestors().OfType<DiskFolderNode>().FirstOrDefault(folder => folder.ArchiveSession != null)?.ArchiveSession ?? Rdr2,
        _ => null,
    };

    internal Func<byte[], Rdr2MetadataDocument>? Rdr2MetadataReader(string filename, Rdr2ArchiveSession? session)
    {
        if (!Rdr2MetadataDocument.IsMetadataName(filename))
            return null;
        var names = MetaNames;
        return session != null ? data => Rdr2MetadataDocument.Read(data, names, session.ReadResource) :
            data => Rdr2MetadataDocument.Read(data, names);
    }
}
