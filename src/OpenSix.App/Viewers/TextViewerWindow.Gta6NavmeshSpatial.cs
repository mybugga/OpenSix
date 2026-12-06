using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    /// <summary>A GTA VI navmesh spatial octree (<c>.zsp</c>) as read-only XML.</summary>
    internal static TextViewerWindow CreateGta6NavmeshSpatialViewer(AppSettings settings, string name, byte[] original, byte[] xml)
    {
        var (decodedXml, xmlFormat) = DecodeText(xml);
        return new TextViewerWindow(settings, name, original, hex: false, isXml: true,
            contentKind: "Grand Theft Auto VI navmesh spatial data", displayText: decodedXml, textExportName: name + ".xml")
        {
            format = xmlFormat,
        };
    }
}
